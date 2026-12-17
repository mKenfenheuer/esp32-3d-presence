// SPDX-License-Identifier: Apache-2.0
#include "transport.h"

#include <cstdio>
#include <cstring>

#include "app_config.h"
#include "batch.h"
#include "ble_scanner.h"
#include "bleloc.pb.h"
#include "enroll.h"
#include "esp_app_desc.h"
#include "esp_log.h"
#include "esp_random.h"
#include "esp_system.h"
#include "frame.h"
#include "led.h"
#include "lwip/netdb.h"
#include "lwip/sockets.h"
#include "mdns.h"
#include "measurement.h"
#include "network.h"
#include "ota.h"
#include "pb_decode.h"
#include "pb_encode.h"
#include "reliability.h"
#include "sdkconfig.h"
#include "settings.h"
#include "tracker_sound.h"
#include "util.h"

static const char* TAG = "transport";

namespace transport {
namespace {

using bleloc::FrameType;

constexpr uint32_t kSessionRefreshMs = 5 * 60 * 1000;  // re-HELLO when the server stays silent
constexpr uint32_t kRollbackDeadlineMs = 5 * 60 * 1000;
constexpr uint32_t kMinBackoffMs = 2000;
constexpr uint32_t kMaxBackoffMs = 60000;

struct EnrolledEvent {
  bool has_irk;
  uint8_t irk[16];
  uint8_t address[6];
  char error[48];  // pairing as central failed; irk and address are empty
};

// A node -> server frame that waits for an acknowledgement.
struct Pending {
  bool used = false;
  FrameType type = FrameType::Hello;
  uint8_t payload[200];
  size_t len = 0;
  bleloc::RetrySchedule retry;
  bleloc::PendingSeqs seqs;
};

enum class State { Resolving, Hello, Connected, Backoff };

class Link {
 public:
  Link(const Provisioning& prov, const uint8_t node_id[6], uint32_t boot_count, QueueHandle_t q)
      : prov_(prov), boot_count_(boot_count), queue_(q),
        table_(table_hashes_, table_seen_, BLELOC_MAX_DEVICES) {
    std::memcpy(node_id_, node_id, 6);
    session_ = esp_random();
    if (session_ == 0) session_ = 1;
    guard_.reset(session_);
    events_ = xQueueCreate(2, sizeof(EnrolledEvent));
  }

  QueueHandle_t events() const { return events_; }
  void run();
  void fill_status(Status* s) const;

 private:
  // Network and discovery
  bool open_socket();
  void close_socket();
  bool resolve_server();

  // Sending
  uint32_t send_frame(FrameType type, const uint8_t* payload, size_t len);
  void start_pending(Pending& p, FrameType type, const uint8_t* payload, size_t len);
  void service_pending(Pending& p, uint32_t now);
  void start_hello(uint32_t challenge);
  void send_heartbeat();
  void send_ack(uint32_t acked_seq, bleloc_v1_Ack_Result result, const char* message);
  void add_measurement(const RawMeasurement& m);
  void flush();

  // Receiving
  void receive_all();
  void handle_frame(const bleloc::FrameHeader& h, const uint8_t* payload, size_t len);
  void handle_config(const bleloc::FrameHeader& h, const uint8_t* payload, size_t len);
  void handle_command(const bleloc::FrameHeader& h, const uint8_t* payload, size_t len);
  void handle_ack(const bleloc::FrameHeader& h, const uint8_t* payload, size_t len);
  void session_confirmed();

  void enter_backoff();
  void update_led();

  Provisioning prov_;
  uint8_t node_id_[6];
  uint32_t boot_count_;
  uint32_t session_;
  QueueHandle_t queue_;
  QueueHandle_t events_;

  int sock_ = -1;
  sockaddr_in server_ = {};
  State state_ = State::Resolving;
  uint32_t seq_ = 0;
  bleloc::ServerFrameGuard guard_;
  Pending hello_;
  Pending enrolled_;
  bleloc::MeasurementBatch batch_;
  uint32_t backoff_ms_ = kMinBackoffMs;
  uint32_t backoff_until_ = 0;
  uint32_t next_heartbeat_ = 0;
  uint32_t last_server_rx_ = 0;
  uint32_t reboot_at_ = 0;
  bool reboot_pending_ = false;
  bool ever_connected_ = false;
  uint32_t frames_sent_ = 0;
  uint32_t batch_dropped_ = 0;

  uint32_t table_hashes_[BLELOC_MAX_DEVICES];
  uint32_t table_seen_[BLELOC_MAX_DEVICES];
  bleloc::DeviceTable table_;

  uint8_t tx_[bleloc::kMaxFrameSize];
  uint8_t rx_[bleloc::kMaxFrameSize + 64];
  uint8_t payload_[bleloc::kMaxPayloadSize];
  bleloc_v1_Config config_msg_;
};

Link* s_link = nullptr;

// ---------------------------------------------------------------- network

bool Link::open_socket() {
  if (sock_ >= 0) return true;
  sock_ = socket(AF_INET, SOCK_DGRAM, IPPROTO_IP);
  if (sock_ < 0) {
    ESP_LOGE(TAG, "socket: errno %d", errno);
    return false;
  }
  sockaddr_in local = {};
  local.sin_family = AF_INET;
  local.sin_addr.s_addr = htonl(INADDR_ANY);
  local.sin_port = 0;
  if (bind(sock_, reinterpret_cast<sockaddr*>(&local), sizeof(local)) != 0) {
    ESP_LOGE(TAG, "bind: errno %d", errno);
    close_socket();
    return false;
  }
  return true;
}

void Link::close_socket() {
  if (sock_ >= 0) {
    close(sock_);
    sock_ = -1;
  }
}

bool Link::resolve_server() {
  server_ = {};
  server_.sin_family = AF_INET;
  if (prov_.server_host[0]) {
    addrinfo hints = {};
    hints.ai_family = AF_INET;
    hints.ai_socktype = SOCK_DGRAM;
    addrinfo* res = nullptr;
    if (getaddrinfo(prov_.server_host, nullptr, &hints, &res) != 0 || !res) {
      ESP_LOGW(TAG, "cannot resolve %s", prov_.server_host);
      return false;
    }
    server_.sin_addr = reinterpret_cast<sockaddr_in*>(res->ai_addr)->sin_addr;
    freeaddrinfo(res);
    server_.sin_port = htons(prov_.server_port ? prov_.server_port : bleloc::kDefaultPort);
  } else {
    mdns_result_t* results = nullptr;
    if (mdns_query_ptr("_bleloc", "_udp", 3000, 4, &results) != ESP_OK || !results) {
      ESP_LOGW(TAG, "no _bleloc._udp server found via mDNS");
      return false;
    }
    bool found = false;
    for (mdns_result_t* r = results; r && !found; r = r->next) {
      for (mdns_ip_addr_t* a = r->addr; a; a = a->next) {
        if (a->addr.type == ESP_IPADDR_TYPE_V4) {
          server_.sin_addr.s_addr = a->addr.u_addr.ip4.addr;
          server_.sin_port = htons(r->port ? r->port : bleloc::kDefaultPort);
          found = true;
          break;
        }
      }
    }
    mdns_query_results_free(results);
    if (!found) return false;
  }
  char ip[16];
  inet_ntoa_r(server_.sin_addr, ip, sizeof(ip));
  ESP_LOGI(TAG, "server %s:%u", ip, ntohs(server_.sin_port));
  return true;
}

// ---------------------------------------------------------------- sending

uint32_t Link::send_frame(FrameType type, const uint8_t* payload, size_t len) {
  bleloc::FrameHeader h;
  h.type = type;
  std::memcpy(h.node_id, node_id_, 6);
  h.seq = ++seq_;
  h.timestamp = now_ms();
  const size_t n = bleloc::frame_encode(h, payload, len, prov_.key, tx_, sizeof(tx_));
  if (n == 0) {
    ESP_LOGE(TAG, "frame too large (%u bytes payload)", static_cast<unsigned>(len));
    return h.seq;
  }
  if (sock_ >= 0 &&
      sendto(sock_, tx_, n, 0, reinterpret_cast<sockaddr*>(&server_), sizeof(server_)) == ssize_t(n)) {
    ++frames_sent_;
  }
  return h.seq;
}

void Link::start_pending(Pending& p, FrameType type, const uint8_t* payload, size_t len) {
  if (len > sizeof(p.payload)) return;
  p.used = true;
  p.type = type;
  std::memcpy(p.payload, payload, len);
  p.len = len;
  p.seqs.clear();
  p.seqs.add(send_frame(type, p.payload, p.len));
  p.retry.start(now_ms());
}

void Link::service_pending(Pending& p, uint32_t now) {
  if (!p.used) return;
  switch (p.retry.poll(now)) {
    case bleloc::RetrySchedule::Action::Wait:
      break;
    case bleloc::RetrySchedule::Action::Resend:
      p.seqs.add(send_frame(p.type, p.payload, p.len));
      break;
    case bleloc::RetrySchedule::Action::GiveUp:
      p.used = false;
      if (p.type == FrameType::Hello) {
        ESP_LOGW(TAG, "server does not answer HELLO");
        enter_backoff();
      } else {
        ESP_LOGW(TAG, "frame type %d not acknowledged", int(p.type));
      }
      break;
  }
}

void Link::start_hello(uint32_t challenge) {
  bleloc_v1_Hello msg = bleloc_v1_Hello_init_zero;
  copy_str(msg.board, sizeof(msg.board), BLELOC_BOARD);
  copy_str(msg.chip, sizeof(msg.chip), CONFIG_IDF_TARGET);
  copy_str(msg.firmware, sizeof(msg.firmware), esp_app_get_description()->version);
  msg.config_hash = settings::snapshot().config_hash;
  msg.boot_count = boot_count_;
  msg.session = session_;
  msg.challenge = challenge;
  msg.max_devices = BLELOC_MAX_DEVICES;
  copy_str(msg.name, sizeof(msg.name), prov_.name);
  uint8_t ip[4];
  if (network::ipv4(ip)) {
    msg.ip.size = 4;
    std::memcpy(msg.ip.bytes, ip, 4);
  }
  uint8_t buf[bleloc_v1_Hello_size];
  pb_ostream_t s = pb_ostream_from_buffer(buf, sizeof(buf));
  if (!pb_encode(&s, bleloc_v1_Hello_fields, &msg)) return;
  start_pending(hello_, FrameType::Hello, buf, s.bytes_written);
  if (state_ != State::Connected) state_ = State::Hello;
}

void Link::send_heartbeat() {
  bleloc_v1_Heartbeat msg = bleloc_v1_Heartbeat_init_zero;
  copy_str(msg.firmware, sizeof(msg.firmware), esp_app_get_description()->version);
  msg.uptime_s = static_cast<uint32_t>(esp_timer_get_time() / 1000000);
  msg.free_heap = esp_get_free_heap_size();
  msg.wifi_rssi = network::rssi();
  msg.dropped_measurements = ble::dropped() + batch_dropped_;
  msg.adverts_seen = ble::adverts_seen();
  msg.frames_sent = frames_sent_ + 1;
  const Settings s = settings::snapshot();
  msg.config_hash = s.config_hash;
  msg.tracked_devices = static_cast<uint32_t>(table_.active(now_ms(), s.forget_ms));
  copy_str(msg.ota_status, sizeof(msg.ota_status), ota::status());
  tracker_sound::status(msg.action_status, sizeof(msg.action_status));
  uint8_t buf[bleloc_v1_Heartbeat_size];
  pb_ostream_t st = pb_ostream_from_buffer(buf, sizeof(buf));
  if (pb_encode(&st, bleloc_v1_Heartbeat_fields, &msg)) send_frame(FrameType::Heartbeat, buf, st.bytes_written);
}

void Link::send_ack(uint32_t acked_seq, bleloc_v1_Ack_Result result, const char* message) {
  bleloc_v1_Ack msg = bleloc_v1_Ack_init_zero;
  msg.session = session_;
  msg.acked_seq = acked_seq;
  msg.result = result;
  if (message) copy_str(msg.message, sizeof(msg.message), message);
  uint8_t buf[bleloc_v1_Ack_size];
  pb_ostream_t s = pb_ostream_from_buffer(buf, sizeof(buf));
  if (pb_encode(&s, bleloc_v1_Ack_fields, &msg)) send_frame(FrameType::Ack, buf, s.bytes_written);
}

void Link::add_measurement(const RawMeasurement& r) {
  table_.touch(r.id, r.rx_ms);
  if (state_ != State::Connected) return;
  bleloc_v1_Measurement m = bleloc_v1_Measurement_init_zero;
  std::memcpy(m.device_id, r.id, sizeof(m.device_id));
  m.device_id[sizeof(m.device_id) - 1] = 0;
  m.rssi = r.rssi;
  m.has_tx_power = r.has_tx_power;
  m.tx_power = r.has_tx_power ? r.tx_power : 0;
  if (r.include_address) std::memcpy(m.address, r.address, 6);
  m.address_type = r.address_type;
  if (r.findmy) {
    m.findmy_status = r.findmy_status;
    m.findmy_key_fragment.size = r.fragment_len;
    std::memcpy(m.findmy_key_fragment.bytes, r.fragment, r.fragment_len);
  }
  copy_str(m.name, sizeof(m.name), r.name);
  m.connectable = r.connectable;
  m.company_id = r.company_id;
  m.tracker = static_cast<bleloc_v1_TrackerNetwork>(r.tracker);
  m.tracker_separated = r.tracker_separated;
  m.tracker_info = r.tracker_info;
  if (!batch_.fits(m)) flush();
  if (!batch_.add(m, r.rx_ms)) ++batch_dropped_;
}

void Link::flush() {
  if (batch_.empty()) return;
  const uint32_t ts = now_ms();
  const size_t n = batch_.encode(ts, payload_, sizeof(payload_));
  if (n > 0) {
    send_frame(FrameType::Measurements, payload_, n);
  } else {
    batch_dropped_ += batch_.count();
  }
  batch_.clear();
}

// ---------------------------------------------------------------- receiving

void Link::receive_all() {
  if (sock_ < 0) return;
  for (;;) {
    sockaddr_in from = {};
    socklen_t from_len = sizeof(from);
    const ssize_t n = recvfrom(sock_, rx_, sizeof(rx_), MSG_DONTWAIT, reinterpret_cast<sockaddr*>(&from), &from_len);
    if (n <= 0) return;
    bleloc::FrameHeader h;
    if (bleloc::frame_peek(rx_, size_t(n), &h) != bleloc::FrameError::Ok) continue;
    if (std::memcmp(h.node_id, node_id_, 6) != 0) continue;
    const uint8_t* payload = nullptr;
    size_t len = 0;
    if (bleloc::frame_decode(rx_, size_t(n), prov_.key, &h, &payload, &len) != bleloc::FrameError::Ok) {
      ESP_LOGW(TAG, "dropped frame with invalid HMAC");
      continue;
    }
    handle_frame(h, payload, len);
  }
}

void Link::handle_frame(const bleloc::FrameHeader& h, const uint8_t* payload, size_t len) {
  switch (h.type) {
    case FrameType::Config: handle_config(h, payload, len); break;
    case FrameType::Command: handle_command(h, payload, len); break;
    case FrameType::Ack: handle_ack(h, payload, len); break;
    default: break;  // node -> server types are not valid here
  }
}

void Link::handle_config(const bleloc::FrameHeader& h, const uint8_t* payload, size_t len) {
  config_msg_ = bleloc_v1_Config_init_zero;
  pb_istream_t is = pb_istream_from_buffer(payload, len);
  if (!pb_decode(&is, bleloc_v1_Config_fields, &config_msg_)) {
    ESP_LOGW(TAG, "invalid CONFIG: %s", PB_GET_ERROR(&is));
    return;
  }
  if (guard_.check(h.seq, config_msg_.session, false) != bleloc::ServerFrameGuard::Verdict::Accept) return;
  guard_.commit(h.seq);
  last_server_rx_ = now_ms();
  settings::apply(config_msg_, payload, len, true);
  ble::update_beacon();
  ble::update_scan();
  send_ack(h.seq, bleloc_v1_Ack_Result_OK, nullptr);
  if (hello_.used) session_confirmed();
  update_led();
}

void Link::handle_ack(const bleloc::FrameHeader& h, const uint8_t* payload, size_t len) {
  bleloc_v1_Ack msg = bleloc_v1_Ack_init_zero;
  pb_istream_t is = pb_istream_from_buffer(payload, len);
  if (!pb_decode(&is, bleloc_v1_Ack_fields, &msg)) return;
  if (guard_.check(h.seq, msg.session, false) != bleloc::ServerFrameGuard::Verdict::Accept) return;
  guard_.commit(h.seq);
  last_server_rx_ = now_ms();
  if (hello_.used && hello_.seqs.contains(msg.acked_seq)) session_confirmed();
  if (enrolled_.used && enrolled_.seqs.contains(msg.acked_seq)) {
    enrolled_.used = false;
    ESP_LOGI(TAG, "server confirmed enrollment");
  }
}

void Link::handle_command(const bleloc::FrameHeader& h, const uint8_t* payload, size_t len) {
  bleloc_v1_Command cmd = bleloc_v1_Command_init_zero;
  pb_istream_t is = pb_istream_from_buffer(payload, len);
  if (!pb_decode(&is, bleloc_v1_Command_fields, &cmd)) return;
  const bool request_hello = cmd.action == bleloc_v1_Command_Action_REQUEST_HELLO;
  if (guard_.check(h.seq, cmd.session, request_hello) != bleloc::ServerFrameGuard::Verdict::Accept) return;
  guard_.commit(h.seq);
  last_server_rx_ = now_ms();

  switch (cmd.action) {
    case bleloc_v1_Command_Action_REQUEST_HELLO:
      // The HELLO itself answers the request; the server has no session for an ACK yet.
      ESP_LOGI(TAG, "server requested HELLO");
      start_hello(cmd.challenge);
      return;
    case bleloc_v1_Command_Action_REBOOT:
      send_ack(h.seq, bleloc_v1_Ack_Result_OK, nullptr);
      reboot_pending_ = true;
      reboot_at_ = now_ms() + 500;
      return;
    case bleloc_v1_Command_Action_OTA_UPDATE: {
      if (cmd.sha256.size != 32) {
        send_ack(h.seq, bleloc_v1_Ack_Result_INVALID, "sha256 missing");
        return;
      }
      const ota::StartResult r = ota::start(cmd.url, cmd.sha256.bytes);
      send_ack(h.seq,
               r == ota::StartResult::Started ? bleloc_v1_Ack_Result_OK
               : r == ota::StartResult::Busy  ? bleloc_v1_Ack_Result_BUSY
                                              : bleloc_v1_Ack_Result_INVALID,
               r == ota::StartResult::Started ? "update started" : nullptr);
      return;
    }
    case bleloc_v1_Command_Action_ENROLL_START: {
      if (tracker_sound::active()) {
        send_ack(h.seq, bleloc_v1_Ack_Result_BUSY, "tracker sound running");
        return;
      }
      const esp_err_t err = enroll::start(cmd.enroll_name, cmd.enroll_timeout_s, notify_enrolled);
      send_ack(h.seq, err == ESP_OK ? bleloc_v1_Ack_Result_OK : bleloc_v1_Ack_Result_ERROR, nullptr);
      return;
    }
    case bleloc_v1_Command_Action_PAIR: {
      if (cmd.pair_address.size != 6) {
        send_ack(h.seq, bleloc_v1_Ack_Result_INVALID, "address missing");
        return;
      }
      if (tracker_sound::active()) {
        send_ack(h.seq, bleloc_v1_Ack_Result_BUSY, "tracker sound running");
        return;
      }
      const esp_err_t err = enroll::pair(cmd.pair_address.bytes, static_cast<uint8_t>(cmd.pair_address_type),
                                         cmd.enroll_timeout_s, notify_enrolled, notify_pair_failed);
      send_ack(h.seq,
               err == ESP_OK                  ? bleloc_v1_Ack_Result_OK
               : err == ESP_ERR_INVALID_STATE ? bleloc_v1_Ack_Result_BUSY
                                              : bleloc_v1_Ack_Result_ERROR,
               err == ESP_OK ? "connecting" : nullptr);
      return;
    }
    case bleloc_v1_Command_Action_TRACKER_SOUND: {
      // The result follows in Heartbeat.action_status.
      const tracker_sound::StartResult r =
          tracker_sound::start(cmd.pair_address.bytes, cmd.pair_address.size,
                               static_cast<uint8_t>(cmd.pair_address_type), static_cast<uint8_t>(cmd.tracker));
      send_ack(h.seq,
               r == tracker_sound::StartResult::Started ? bleloc_v1_Ack_Result_OK
               : r == tracker_sound::StartResult::Busy  ? bleloc_v1_Ack_Result_BUSY
                                                        : bleloc_v1_Ack_Result_INVALID,
               r == tracker_sound::StartResult::Started ? "connecting"
               : r == tracker_sound::StartResult::Busy  ? nullptr
                                                        : "address missing");
      return;
    }
    case bleloc_v1_Command_Action_ENROLL_STOP:
      enroll::stop();
      send_ack(h.seq, bleloc_v1_Ack_Result_OK, nullptr);
      return;
    case bleloc_v1_Command_Action_IDENTIFY:
      if (!led::available()) {
        send_ack(h.seq, bleloc_v1_Ack_Result_UNSUPPORTED, "no LED");
        return;
      }
      led::identify(cmd.identify_s ? cmd.identify_s : 10);
      send_ack(h.seq, bleloc_v1_Ack_Result_OK, nullptr);
      return;
    default:
      send_ack(h.seq, bleloc_v1_Ack_Result_UNSUPPORTED, nullptr);
      return;
  }
}

void Link::session_confirmed() {
  hello_.used = false;
  hello_.retry.stop();
  if (state_ != State::Connected) {
    ESP_LOGI(TAG, "session open (boot %lu)", static_cast<unsigned long>(boot_count_));
    state_ = State::Connected;
    next_heartbeat_ = now_ms();
  }
  backoff_ms_ = kMinBackoffMs;
  last_server_rx_ = now_ms();
  ever_connected_ = true;
  ota::mark_valid();
  update_led();
}

void Link::enter_backoff() {
  state_ = State::Backoff;
  batch_.clear();
  backoff_until_ = now_ms() + backoff_ms_;
  ESP_LOGI(TAG, "retrying in %lu ms", static_cast<unsigned long>(backoff_ms_));
  backoff_ms_ = backoff_ms_ * 2 > kMaxBackoffMs ? kMaxBackoffMs : backoff_ms_ * 2;
  update_led();
}

void Link::update_led() {
  if (state_ == State::Connected) {
    led::set_mode(settings::snapshot().led_enabled ? led::Mode::On : led::Mode::Off);
  } else {
    led::set_mode(led::Mode::SlowBlink);
  }
}

// ---------------------------------------------------------------- main loop

void Link::run() {
  update_led();  // network::start initialised mDNS

  for (;;) {
    const uint32_t loop_start = now_ms();
    if (reboot_pending_ && bleloc::time_reached(loop_start, reboot_at_)) esp_restart();
    if (ota::pending_verify() && !ever_connected_ && loop_start > kRollbackDeadlineMs) ota::rollback();

    if (!network::is_up()) {
      if (state_ != State::Resolving) {
        ESP_LOGW(TAG, "network down");
        state_ = State::Resolving;
        hello_.used = false;
        enrolled_.used = false;
        batch_.clear();
        close_socket();
        update_led();
      }
      xQueueReset(queue_);
      network::wait_up(pdMS_TO_TICKS(1000));
      continue;
    }

    if (state_ == State::Resolving) {
      if (open_socket() && resolve_server()) {
        start_hello(0);
      } else {
        enter_backoff();
      }
    } else if (state_ == State::Backoff && bleloc::time_reached(loop_start, backoff_until_)) {
      state_ = State::Resolving;
      continue;
    }

    RawMeasurement m;
    if (xQueueReceive(queue_, &m, pdMS_TO_TICKS(10)) == pdTRUE) {
      do {
        add_measurement(m);
      } while (xQueueReceive(queue_, &m, 0) == pdTRUE);
    }

    EnrolledEvent ev;
    if (xQueueReceive(events_, &ev, 0) == pdTRUE && state_ == State::Connected) {
      bleloc_v1_Enrolled msg = bleloc_v1_Enrolled_init_zero;
      msg.irk.size = ev.has_irk ? 16 : 0;  // empty: the peer bonded with its fixed address only
      if (ev.has_irk) std::memcpy(msg.irk.bytes, ev.irk, 16);
      msg.address.size = ev.error[0] ? 0 : 6;
      std::memcpy(msg.address.bytes, ev.address, 6);
      copy_str(msg.error, sizeof(msg.error), ev.error);
      uint8_t buf[bleloc_v1_Enrolled_size];
      pb_ostream_t s = pb_ostream_from_buffer(buf, sizeof(buf));
      if (pb_encode(&s, bleloc_v1_Enrolled_fields, &msg)) start_pending(enrolled_, FrameType::Enrolled, buf, s.bytes_written);
    }

    receive_all();

    const uint32_t now = now_ms();
    if (state_ == State::Connected) {
      const Settings s = settings::snapshot();
      if (!batch_.empty() && now - batch_.first_rx_ms() >= s.flush_interval_ms) flush();
      // A new tracker sound result goes out at once, not with the next regular heartbeat.
      const bool sound_changed = tracker_sound::take_changed();
      if (sound_changed || bleloc::time_reached(now, next_heartbeat_)) {
        send_heartbeat();
        next_heartbeat_ = now + s.heartbeat_interval_s * 1000;
      }
      if (!hello_.used && now - last_server_rx_ > kSessionRefreshMs) start_hello(0);
    }
    service_pending(hello_, now);
    service_pending(enrolled_, now);
  }
}

void Link::fill_status(Status* s) const {
  static const char* const kNames[] = {"resolving", "hello", "connected", "backoff"};
  s->started = true;
  s->state = kNames[int(state_)];
  std::memcpy(s->server_ip, &server_.sin_addr.s_addr, 4);
  s->server_port = ntohs(server_.sin_port);
  s->last_rx_age_ms = last_server_rx_ ? now_ms() - last_server_rx_ : 0;
  s->frames_sent = frames_sent_;
  s->boot_count = boot_count_;
}

void task_main(void* arg) {
  static_cast<Link*>(arg)->run();
}

}  // namespace

void start(const Provisioning& prov, const uint8_t node_id[6], uint32_t boot_count, QueueHandle_t measurements) {
  s_link = new Link(prov, node_id, boot_count, measurements);
  xTaskCreate(task_main, "transport", 8192, s_link, 5, nullptr);
}

Status status() {
  Status s;
  if (s_link) s_link->fill_status(&s);
  return s;
}

void notify_enrolled(const uint8_t irk[16], const uint8_t address[6]) {
  if (!s_link) return;
  EnrolledEvent ev = {};
  ev.has_irk = irk != nullptr;
  if (irk) std::memcpy(ev.irk, irk, 16);
  std::memcpy(ev.address, address, 6);
  xQueueSend(s_link->events(), &ev, 0);
}

void notify_pair_failed(const char* error) {
  if (!s_link) return;
  EnrolledEvent ev = {};
  copy_str(ev.error, sizeof(ev.error), error);
  xQueueSend(s_link->events(), &ev, 0);
}

}  // namespace transport
