// SPDX-License-Identifier: Apache-2.0
#include "bleloc_node.h"

#include <cinttypes>
#include <cstdio>
#include <cstring>

#include <esp_heap_caps.h>
#include <esp_mac.h>
#include <esp_netif.h>
#include <esp_random.h>
#include <esp_system.h>
#include <esp_timer.h>
#include <lwip/netdb.h>
#include <sdkconfig.h>

#include "esphome/components/network/util.h"
#include "esphome/components/web_server_base/web_server_base.h"
#include "esphome/core/application.h"
#include "esphome/core/hal.h"
#include "esphome/core/log.h"
#include "esphome/core/version.h"
#ifdef USE_WIFI
#include "esphome/components/wifi/wifi_component.h"
#endif

#include "hex.h"
#include "pb_decode.h"
#include "pb_encode.h"
#include "web_util.h"

namespace esphome::bleloc_esphome {

static const char *const TAG = "bleloc";

static constexpr uint8_t kProvVersion = 1;
static constexpr uint32_t kSessionRefreshMs = 5 * 60 * 1000;  // re-HELLO when the server stays silent
static constexpr uint32_t kMinBackoffMs = 2000;
static constexpr uint32_t kMaxBackoffMs = 60000;
#ifdef USE_MDNS
static constexpr uint32_t kMdnsTimeoutMs = 3000;
#endif
static constexpr const char *kBoard = "esphome";

using ::bleloc::FrameType;

static void copy_str(char *dst, size_t cap, const char *src) {
  if (cap == 0)
    return;
  size_t n = std::strlen(src);
  if (n >= cap)
    n = cap - 1;
  std::memcpy(dst, src, n);
  dst[n] = 0;
}

static std::string json_str(const char *text) { return "\"" + ::bleloc::json_escape(text) + "\""; }

// ---------------------------------------------------------------- HTTP adoption API

// GET /api/status and POST /api/adopt, the same API the BLE-Loc firmware offers. The
// BLE-Loc server and the Home Assistant integration use it to hand over the node key.
class BleLocHttpHandler : public AsyncWebHandler {
 public:
  explicit BleLocHttpHandler(BleLocNode *node) : node_(node) {}

  bool canHandle(AsyncWebServerRequest *request) const override {
    char buf[AsyncWebServerRequest::URL_BUF_SIZE];
    StringRef url = request->url_to(buf);
    if (url.empty())
      return false;
    return (request->method() == HTTP_GET && std::strcmp(url.c_str(), "/api/status") == 0) ||
           (request->method() == HTTP_POST && std::strcmp(url.c_str(), "/api/adopt") == 0);
  }

  void handleRequest(AsyncWebServerRequest *request) override {
    char buf[AsyncWebServerRequest::URL_BUF_SIZE];
    StringRef url = request->url_to(buf);
    if (std::strcmp(url.c_str(), "/api/status") == 0) {
      request->send(200, "application/json", this->node_->status_json().c_str());
      return;
    }
    // Browsers send an Origin header with every POST; the server and Home Assistant do not.
    // Refusing it keeps other web pages from adopting the node through the user's browser.
    if (request->get_header("Origin").has_value()) {
      request->send(403, "application/json", "{\"ok\":false,\"error\":\"cross-origin request\"}");
      return;
    }
    std::string error;
    const int code = this->node_->adopt(request->arg("key"), request->arg("server_host"),
                                        request->arg("server_port"), request->arg("name"), &error);
    const std::string body = code == 200 ? "{\"ok\":true}" : "{\"ok\":false,\"error\":" + json_str(error.c_str()) + "}";
    request->send(code, "application/json", body.c_str());
  }

 protected:
  BleLocNode *node_;
};

// ---------------------------------------------------------------- setup

BleLocNode::BleLocNode() : table_(table_hashes_, table_seen_, kMaxDevices) {}

void BleLocNode::set_fixed_key(const std::array<uint8_t, 32> &key) {
  std::memcpy(this->key_, key.data(), 32);
  this->fixed_key_ = true;
  this->has_key_flag_ = true;
}

void BleLocNode::set_server(const char *host, uint16_t port) {
  this->yaml_host_ = host;
  this->yaml_port_ = port ? port : ::bleloc::kDefaultPort;
}

void BleLocNode::set_node_name(const char *name) { this->yaml_name_ = name; }

void BleLocNode::setup() {
  esp_read_mac(this->node_id_, ESP_MAC_BASE);
  ::bleloc::to_hex(this->node_id_, 6, this->node_id_hex_);

  // The server accepts a HELLO of a new boot only with a higher boot count (replay protection).
  ESPPreferenceObject boot_pref = global_preferences->make_preference<uint32_t>(fnv1_hash("bleloc_boot"));
  uint32_t boot = 0;
  boot_pref.load(&boot);
  this->boot_count_ = boot + 1;
  boot_pref.save(&this->boot_count_);

  this->prov_pref_ = global_preferences->make_preference<Provisioning>(fnv1_hash("bleloc_prov"));
  if (!this->prov_pref_.load(&this->prov_) || this->prov_.version != kProvVersion)
    this->prov_ = Provisioning{};
  global_preferences->sync();
  if (!this->fixed_key_ && this->prov_.has_key) {
    std::memcpy(this->key_, this->prov_.key, 32);
    this->has_key_flag_ = true;
  }

  this->session_ = esp_random();
  if (this->session_ == 0)
    this->session_ = 1;
  this->guard_.reset(this->session_);

  if (this->adoption_enabled_ && web_server_base::global_web_server_base != nullptr) {
    web_server_base::global_web_server_base->init();
    this->http_handler_ = new BleLocHttpHandler(this);  // NOLINT(cppcoreguidelines-owning-memory)
    web_server_base::global_web_server_base->add_handler_without_auth(this->http_handler_);
  }
}

void BleLocNode::dump_config() {
  ESP_LOGCONFIG(TAG,
                "BLE-Loc node:\n"
                "  Node id: %s\n"
                "  Key: %s\n"
                "  Server: %s\n"
                "  Adoption: %s\n"
                "  Identify: %s",
                this->node_id_hex_,
                this->fixed_key_ ? "from YAML" : (this->has_key_() ? "from adoption" : "none, waiting for adoption"),
                !this->yaml_host_.empty() ? this->yaml_host_.c_str()
                                          : (this->prov_.host[0] ? this->prov_.host : "mDNS (_bleloc._udp)"),
                this->adoption_enabled_ ? "enabled" : "disabled", this->has_identify_ ? "on_identify" : "not configured");
}

const char *BleLocNode::node_name_() const {
  if (!this->yaml_name_.empty())
    return this->yaml_name_.c_str();
  if (this->prov_.name[0])
    return this->prov_.name;
  const StringRef &friendly = App.get_friendly_name();
  return friendly.empty() ? App.get_name().c_str() : friendly.c_str();
}

// ---------------------------------------------------------------- adoption

std::string BleLocNode::status_json() {
  return std::string("{\"node_id\":\"") + this->node_id_hex_ + "\",\"name\":" + json_str(this->node_name_()) +
         ",\"board\":\"" + kBoard + "\",\"firmware\":\"" + ESPHOME_VERSION + "\",\"esphome\":true" +
         ",\"has_key\":" + (this->has_key_() ? "true" : "false") + ",\"admin_set\":false}";
}

int BleLocNode::adopt(const std::string &key, const std::string &host, const std::string &port,
                      const std::string &name, std::string *error) {
  if (this->has_key_()) {
    *error = "already adopted";
    return 403;
  }
  AdoptRequest req;
  char text[80];
  copy_str(text, sizeof(text), key.c_str());
  ::bleloc::trim(text);
  if (!::bleloc::parse_hex(text, req.key, sizeof(req.key))) {
    *error = "key must have 64 hex characters";
    return 400;
  }
  long port_value = ::bleloc::kDefaultPort;
  if (!port.empty()) {
    char *end = nullptr;
    port_value = std::strtol(port.c_str(), &end, 10);
    if (end == nullptr || *end != 0 || port_value < 1 || port_value > 65535) {
      *error = "invalid server_port";
      return 400;
    }
  }
  if (host.size() >= sizeof(req.host)) {
    *error = "invalid server_host";
    return 400;
  }
  if (name.size() >= sizeof(req.name)) {
    *error = "name too long";
    return 400;
  }
  copy_str(req.host, sizeof(req.host), host.c_str());
  ::bleloc::trim(req.host);
  copy_str(req.name, sizeof(req.name), name.c_str());
  ::bleloc::trim(req.name);
  req.port = static_cast<uint16_t>(port_value);
  req.pending = true;
  {
    std::lock_guard<std::mutex> lock(this->adopt_lock_);
    this->adopt_request_ = req;
  }
  // From here on a second adoption is refused; the main loop stores the key.
  this->has_key_flag_ = true;
  return 200;
}

void BleLocNode::apply_adoption_() {
  AdoptRequest req;
  {
    std::lock_guard<std::mutex> lock(this->adopt_lock_);
    if (!this->adopt_request_.pending)
      return;
    req = this->adopt_request_;
    this->adopt_request_.pending = false;
  }
  Provisioning p{};
  p.version = kProvVersion;
  p.has_key = 1;
  std::memcpy(p.key, req.key, 32);
  copy_str(p.host, sizeof(p.host), req.host);
  p.port = req.port;
  copy_str(p.name, sizeof(p.name), req.name);
  this->prov_ = p;
  std::memcpy(this->key_, p.key, 32);
  if (!this->prov_pref_.save(&this->prov_) || !global_preferences->sync())
    ESP_LOGE(TAG, "Saving the node key failed");
  ESP_LOGI(TAG, "Adopted, server %s:%u", p.host[0] ? p.host : "(mDNS)", p.port);
  this->restart_link_();
}

void BleLocNode::reset() {
  if (this->fixed_key_) {
    ESP_LOGW(TAG, "The key comes from the YAML configuration; remove it there to adopt the node again");
    return;
  }
  this->prov_ = Provisioning{};
  this->prov_pref_.save(&this->prov_);
  global_preferences->sync();
  std::memset(this->key_, 0, sizeof(this->key_));
  this->has_key_flag_ = false;
  ESP_LOGI(TAG, "Key forgotten, waiting for adoption");
  this->restart_link_();
}

void BleLocNode::restart_link_() {
  this->close_socket_();
  this->hello_.used = false;
  this->batch_.clear();
  this->state_ = State::WaitNetwork;
  this->backoff_ms_ = kMinBackoffMs;
  this->logged_server_ = false;
#ifdef USE_MDNS
  if (this->search_ != nullptr) {
    mdns_query_async_delete(this->search_);
    this->search_ = nullptr;
  }
#endif
  // A new session: the server opens it with the next HELLO.
  this->session_ = esp_random() | 1u;
  this->guard_.reset(this->session_);
  this->seq_ = 0;
}

void BleLocNode::announce_() {
#ifdef USE_MDNS
  if (!this->adoption_enabled_ || this->http_handler_ == nullptr)
    return;
  const bool adopted = this->has_key_();
  if (this->announced_ && this->announced_adopted_ == adopted)
    return;
  const char *adopted_text = adopted ? "1" : "0";
  if (this->announced_) {
    mdns_service_txt_item_set("_bleloc-node", "_tcp", "adopted", adopted_text);
  } else {
    mdns_txt_item_t txt[] = {
        {"id", this->node_id_hex_}, {"adopted", adopted_text}, {"board", kBoard},
        {"fw", ESPHOME_VERSION},    {"name", this->node_name_()},
    };
    if (mdns_service_add(nullptr, "_bleloc-node", "_tcp", this->http_port_, txt, sizeof(txt) / sizeof(txt[0])) !=
        ESP_OK)
      return;  // mDNS not up yet, try again in the next loop
  }
  this->announced_ = true;
  this->announced_adopted_ = adopted;
#endif
}

// ---------------------------------------------------------------- advertisements

bool BleLocNode::parse_device(const esp32_ble_tracker::ESPBTDevice &device) {
  ++this->adverts_seen_;
  const auto &r = device.get_scan_result();
  const uint32_t now = millis();
  const Settings &s = this->settings_;
  if (r.rssi < s.min_rssi || r.rssi == 127)
    return false;

  ::bleloc::AdvInput in;
  std::memcpy(in.addr, r.bda, 6);  // Bluedroid keeps the address MSB first, as printed
  in.random = r.ble_addr_type == BLE_ADDR_TYPE_RANDOM || r.ble_addr_type == BLE_ADDR_TYPE_RPA_RANDOM;
  in.data = r.ble_adv;
  in.len = static_cast<size_t>(r.adv_data_len) + r.scan_rsp_len;
  ::bleloc::DeriveOptions opt;
  opt.irks = s.irks;
  opt.irk_count = s.irk_count;
  opt.report_unresolved_rpa = s.report_unresolved_rpa;
  ::bleloc::DeviceInfo info;
  if (!::bleloc::derive_device(in, opt, &info))
    return false;
  for (size_t i = 0; i < s.ignore_count; ++i) {
    if (::bleloc::has_prefix(info.id, s.ignore_prefixes[i]))
      return false;
  }

  this->table_.touch(info.id, now);
  if (this->state_ != State::Connected)
    return false;

  bleloc_v1_Measurement m = bleloc_v1_Measurement_init_zero;
  copy_str(m.device_id, sizeof(m.device_id), info.id);
  m.rssi = r.rssi;
  m.has_tx_power = info.has_tx_power;
  m.tx_power = info.has_tx_power ? info.tx_power : 0;
  m.address_type = in.random ? 1 : 0;
  // Trackers carry their address so the server can identify them; names on request.
  const bool tracker = info.tracker != ::bleloc::TrackerNetwork::None;
  if (info.findmy || tracker || s.report_names)
    std::memcpy(m.address, in.addr, 6);
  if (info.findmy) {
    m.findmy_status = info.findmy_status;
    m.findmy_key_fragment.size = info.findmy_fragment_len;
    std::memcpy(m.findmy_key_fragment.bytes, info.findmy_fragment, info.findmy_fragment_len);
  }
  if (s.report_names) {
    copy_str(m.name, sizeof(m.name), info.name);
    m.company_id = info.company_id;
  }
  m.tracker = static_cast<bleloc_v1_TrackerNetwork>(info.tracker);
  m.tracker_separated = info.tracker_separated;
  m.tracker_info = info.tracker_info;
  if (!this->batch_.fits(m))
    this->flush_();
  if (!this->batch_.add(m, now))
    ++this->dropped_;
  return false;  // other listeners still see the device
}

// ---------------------------------------------------------------- network

bool BleLocNode::open_socket_() {
  if (this->sock_ >= 0)
    return true;
  this->sock_ = ::socket(AF_INET, SOCK_DGRAM, IPPROTO_IP);
  if (this->sock_ < 0) {
    ESP_LOGE(TAG, "socket: errno %d", errno);
    return false;
  }
  sockaddr_in local{};
  local.sin_family = AF_INET;
  local.sin_addr.s_addr = htonl(INADDR_ANY);
  local.sin_port = 0;
  if (::bind(this->sock_, reinterpret_cast<sockaddr *>(&local), sizeof(local)) != 0) {
    ESP_LOGE(TAG, "bind: errno %d", errno);
    this->close_socket_();
    return false;
  }
  const int flags = ::fcntl(this->sock_, F_GETFL, 0);
  ::fcntl(this->sock_, F_SETFL, flags | O_NONBLOCK);
  return true;
}

void BleLocNode::close_socket_() {
  if (this->sock_ >= 0) {
    ::close(this->sock_);
    this->sock_ = -1;
  }
}

// Returns true when the server address is known now; false with search_ set while mDNS runs.
bool BleLocNode::start_resolve_() {
  this->server_ = {};
  this->server_.sin_family = AF_INET;
  const char *host = !this->yaml_host_.empty() ? this->yaml_host_.c_str() : this->prov_.host;
  const uint16_t port = !this->yaml_host_.empty() ? this->yaml_port_ : (this->prov_.port ? this->prov_.port : ::bleloc::kDefaultPort);
  if (host[0]) {
    in_addr addr{};
    if (::inet_aton(host, &addr) == 0) {
      // A host name: a short blocking lookup, only on (re)connects.
      addrinfo hints{};
      hints.ai_family = AF_INET;
      hints.ai_socktype = SOCK_DGRAM;
      addrinfo *res = nullptr;
      if (::getaddrinfo(host, nullptr, &hints, &res) != 0 || res == nullptr) {
        ESP_LOGW(TAG, "Cannot resolve %s", host);
        return false;
      }
      addr = reinterpret_cast<sockaddr_in *>(res->ai_addr)->sin_addr;
      ::freeaddrinfo(res);
    }
    this->server_.sin_addr = addr;
    this->server_.sin_port = htons(port);
    return true;
  }
#ifdef USE_MDNS
  if (this->search_ == nullptr)
    this->search_ = mdns_query_async_new(nullptr, "_bleloc", "_udp", MDNS_TYPE_PTR, kMdnsTimeoutMs, 4, nullptr);
  return false;
#else
  ESP_LOGW(TAG, "No server configured and mDNS is disabled");
  return false;
#endif
}

// Polls a running mDNS search. Returns true once the server address is known.
bool BleLocNode::poll_resolve_() {
#ifdef USE_MDNS
  if (this->search_ == nullptr)
    return false;
  mdns_result_t *results = nullptr;
  uint8_t count = 0;
  if (!mdns_query_async_get_results(this->search_, 0, &results, &count))
    return false;  // still searching
  mdns_query_async_delete(this->search_);
  this->search_ = nullptr;
  bool found = false;
  for (mdns_result_t *r = results; r != nullptr && !found; r = r->next) {
    for (mdns_ip_addr_t *a = r->addr; a != nullptr; a = a->next) {
      if (a->addr.type == ESP_IPADDR_TYPE_V4) {
        this->server_.sin_addr.s_addr = a->addr.u_addr.ip4.addr;
        this->server_.sin_port = htons(r->port ? r->port : ::bleloc::kDefaultPort);
        found = true;
        break;
      }
    }
  }
  if (results != nullptr)
    mdns_query_results_free(results);
  if (!found)
    ESP_LOGW(TAG, "No BLE-Loc server found via mDNS (_bleloc._udp)");
  return found;
#else
  return false;
#endif
}

// ---------------------------------------------------------------- sending

uint32_t BleLocNode::send_frame_(FrameType type, const uint8_t *payload, size_t len) {
  ::bleloc::FrameHeader h;
  h.type = type;
  std::memcpy(h.node_id, this->node_id_, 6);
  h.seq = ++this->seq_;
  h.timestamp = millis();
  const size_t n = ::bleloc::frame_encode(h, payload, len, this->key_, this->tx_, sizeof(this->tx_));
  if (n == 0) {
    ESP_LOGE(TAG, "Frame too large (%u bytes payload)", static_cast<unsigned>(len));
    return h.seq;
  }
  if (this->sock_ >= 0 && ::sendto(this->sock_, this->tx_, n, 0, reinterpret_cast<sockaddr *>(&this->server_),
                                   sizeof(this->server_)) == static_cast<ssize_t>(n))
    ++this->frames_sent_;
  return h.seq;
}

void BleLocNode::start_pending_(Pending &p, FrameType type, const uint8_t *payload, size_t len) {
  if (len > sizeof(p.payload))
    return;
  p.used = true;
  p.type = type;
  std::memcpy(p.payload, payload, len);
  p.len = len;
  p.seqs.clear();
  p.seqs.add(this->send_frame_(type, p.payload, p.len));
  p.retry.start(millis());
}

void BleLocNode::service_pending_(Pending &p, uint32_t now) {
  if (!p.used)
    return;
  switch (p.retry.poll(now)) {
    case ::bleloc::RetrySchedule::Action::Wait:
      break;
    case ::bleloc::RetrySchedule::Action::Resend:
      p.seqs.add(this->send_frame_(p.type, p.payload, p.len));
      break;
    case ::bleloc::RetrySchedule::Action::GiveUp:
      p.used = false;
      if (p.type == FrameType::Hello) {
        ESP_LOGW(TAG, "The server does not answer HELLO");
        this->enter_backoff_();
      }
      break;
  }
}

void BleLocNode::start_hello_(uint32_t challenge) {
  bleloc_v1_Hello msg = bleloc_v1_Hello_init_zero;
  copy_str(msg.board, sizeof(msg.board), kBoard);
  copy_str(msg.chip, sizeof(msg.chip), CONFIG_IDF_TARGET);
  copy_str(msg.firmware, sizeof(msg.firmware), ESPHOME_VERSION);
  msg.config_hash = this->settings_.config_hash;
  msg.boot_count = this->boot_count_;
  msg.session = this->session_;
  msg.challenge = challenge;
  msg.max_devices = kMaxDevices;
  copy_str(msg.name, sizeof(msg.name), this->node_name_());
  esp_netif_t *netif = esp_netif_get_default_netif();
  esp_netif_ip_info_t ip{};
  if (netif != nullptr && esp_netif_get_ip_info(netif, &ip) == ESP_OK && ip.ip.addr != 0) {
    msg.ip.size = 4;
    std::memcpy(msg.ip.bytes, &ip.ip.addr, 4);  // network byte order = printed order
  }
  uint8_t buf[bleloc_v1_Hello_size];
  pb_ostream_t s = pb_ostream_from_buffer(buf, sizeof(buf));
  if (!pb_encode(&s, bleloc_v1_Hello_fields, &msg))
    return;
  this->start_pending_(this->hello_, FrameType::Hello, buf, s.bytes_written);
  if (this->state_ != State::Connected)
    this->state_ = State::Hello;
}

void BleLocNode::send_heartbeat_() {
  bleloc_v1_Heartbeat msg = bleloc_v1_Heartbeat_init_zero;
  copy_str(msg.firmware, sizeof(msg.firmware), ESPHOME_VERSION);
  msg.uptime_s = static_cast<uint32_t>(esp_timer_get_time() / 1000000);
  msg.free_heap = esp_get_free_heap_size();
#ifdef USE_WIFI
  if (wifi::global_wifi_component != nullptr && wifi::global_wifi_component->is_connected())
    msg.wifi_rssi = wifi::global_wifi_component->wifi_rssi();
#endif
  msg.dropped_measurements = this->dropped_;
  msg.adverts_seen = this->adverts_seen_;
  msg.frames_sent = this->frames_sent_ + 1;
  msg.config_hash = this->settings_.config_hash;
  msg.tracked_devices = static_cast<uint32_t>(this->table_.active(millis(), this->settings_.forget_ms));
  uint8_t buf[bleloc_v1_Heartbeat_size];
  pb_ostream_t st = pb_ostream_from_buffer(buf, sizeof(buf));
  if (pb_encode(&st, bleloc_v1_Heartbeat_fields, &msg))
    this->send_frame_(FrameType::Heartbeat, buf, st.bytes_written);
}

void BleLocNode::send_ack_(uint32_t acked_seq, bleloc_v1_Ack_Result result, const char *message) {
  bleloc_v1_Ack msg = bleloc_v1_Ack_init_zero;
  msg.session = this->session_;
  msg.acked_seq = acked_seq;
  msg.result = result;
  if (message != nullptr)
    copy_str(msg.message, sizeof(msg.message), message);
  uint8_t buf[bleloc_v1_Ack_size];
  pb_ostream_t s = pb_ostream_from_buffer(buf, sizeof(buf));
  if (pb_encode(&s, bleloc_v1_Ack_fields, &msg))
    this->send_frame_(FrameType::Ack, buf, s.bytes_written);
}

void BleLocNode::flush_() {
  if (this->batch_.empty())
    return;
  const size_t n = this->batch_.encode(millis(), this->payload_, sizeof(this->payload_));
  if (n > 0) {
    this->send_frame_(FrameType::Measurements, this->payload_, n);
  } else {
    this->dropped_ += this->batch_.count();
  }
  this->batch_.clear();
}

// ---------------------------------------------------------------- receiving

void BleLocNode::receive_all_() {
  if (this->sock_ < 0)
    return;
  for (int i = 0; i < 8; ++i) {
    sockaddr_in from{};
    socklen_t from_len = sizeof(from);
    const ssize_t n = ::recvfrom(this->sock_, this->rx_, sizeof(this->rx_), MSG_DONTWAIT,
                                 reinterpret_cast<sockaddr *>(&from), &from_len);
    if (n <= 0)
      return;
    ::bleloc::FrameHeader h;
    if (::bleloc::frame_peek(this->rx_, size_t(n), &h) != ::bleloc::FrameError::Ok)
      continue;
    if (std::memcmp(h.node_id, this->node_id_, 6) != 0)
      continue;
    const uint8_t *payload = nullptr;
    size_t len = 0;
    if (::bleloc::frame_decode(this->rx_, size_t(n), this->key_, &h, &payload, &len) != ::bleloc::FrameError::Ok) {
      ESP_LOGW(TAG, "Dropped a frame with an invalid HMAC (wrong key?)");
      continue;
    }
    switch (h.type) {
      case FrameType::Config:
        this->handle_config_(h, payload, len);
        break;
      case FrameType::Command:
        this->handle_command_(h, payload, len);
        break;
      case FrameType::Ack:
        this->handle_ack_(h, payload, len);
        break;
      default:
        break;  // node -> server types are not valid here
    }
  }
}

template<typename T> static T clamp_value(T v, T lo, T hi) { return v < lo ? lo : (v > hi ? hi : v); }

void BleLocNode::handle_config_(const ::bleloc::FrameHeader &h, const uint8_t *payload, size_t len) {
  this->config_msg_ = bleloc_v1_Config_init_zero;
  pb_istream_t is = pb_istream_from_buffer(payload, len);
  if (!pb_decode(&is, bleloc_v1_Config_fields, &this->config_msg_)) {
    ESP_LOGW(TAG, "Invalid CONFIG: %s", PB_GET_ERROR(&is));
    return;
  }
  const bleloc_v1_Config &c = this->config_msg_;
  if (this->guard_.check(h.seq, c.session, false) != ::bleloc::ServerFrameGuard::Verdict::Accept)
    return;
  this->guard_.commit(h.seq);
  this->last_server_rx_ = millis();

  Settings s;
  s.min_rssi = c.min_rssi != 0 ? clamp_value<int>(c.min_rssi, -127, 0) : -100;
  s.flush_interval_ms = c.flush_interval_ms != 0 ? clamp_value<uint32_t>(c.flush_interval_ms, 10, 1000) : 50;
  s.heartbeat_interval_s = c.heartbeat_interval_s != 0 ? clamp_value<uint32_t>(c.heartbeat_interval_s, 2, 300) : 10;
  s.report_unresolved_rpa = c.report_unresolved_rpa;
  s.report_names = c.report_names;
  for (pb_size_t i = 0; i < c.irks_count && s.irk_count < kMaxIrks; ++i) {
    if (c.irks[i].irk.size != 16 || c.irks[i].id[0] == 0)
      continue;
    ::bleloc::IrkEntry &e = s.irks[s.irk_count++];
    copy_str(e.id, sizeof(e.id), c.irks[i].id);
    std::memcpy(e.irk, c.irks[i].irk.bytes, 16);
  }
  s.forget_ms = c.forget_ms != 0 ? c.forget_ms : 150000;
  for (pb_size_t i = 0; i < c.ignore_prefixes_count && s.ignore_count < kMaxIgnore; ++i) {
    if (c.ignore_prefixes[i][0] == 0)
      continue;
    copy_str(s.ignore_prefixes[s.ignore_count++], sizeof(s.ignore_prefixes[0]), c.ignore_prefixes[i]);
  }
  s.config_hash = ::bleloc::config_hash(payload, len);
  // The node's own iBeacon (beacon_*) and the LED setting do not apply to an ESPHome device.
  this->settings_ = s;
  ESP_LOGD(TAG, "Config %08" PRIx32 " applied: %u IRKs", s.config_hash, static_cast<unsigned>(s.irk_count));

  this->send_ack_(h.seq, bleloc_v1_Ack_Result_OK, nullptr);
  if (this->hello_.used)
    this->session_confirmed_();
}

void BleLocNode::handle_ack_(const ::bleloc::FrameHeader &h, const uint8_t *payload, size_t len) {
  bleloc_v1_Ack msg = bleloc_v1_Ack_init_zero;
  pb_istream_t is = pb_istream_from_buffer(payload, len);
  if (!pb_decode(&is, bleloc_v1_Ack_fields, &msg))
    return;
  if (this->guard_.check(h.seq, msg.session, false) != ::bleloc::ServerFrameGuard::Verdict::Accept)
    return;
  this->guard_.commit(h.seq);
  this->last_server_rx_ = millis();
  if (this->hello_.used && this->hello_.seqs.contains(msg.acked_seq))
    this->session_confirmed_();
}

void BleLocNode::handle_command_(const ::bleloc::FrameHeader &h, const uint8_t *payload, size_t len) {
  bleloc_v1_Command cmd = bleloc_v1_Command_init_zero;
  pb_istream_t is = pb_istream_from_buffer(payload, len);
  if (!pb_decode(&is, bleloc_v1_Command_fields, &cmd))
    return;
  const bool request_hello = cmd.action == bleloc_v1_Command_Action_REQUEST_HELLO;
  if (this->guard_.check(h.seq, cmd.session, request_hello) != ::bleloc::ServerFrameGuard::Verdict::Accept)
    return;
  this->guard_.commit(h.seq);
  this->last_server_rx_ = millis();

  switch (cmd.action) {
    case bleloc_v1_Command_Action_REQUEST_HELLO:
      // The HELLO itself answers the request; the server has no session for an ACK yet.
      ESP_LOGD(TAG, "Server requested HELLO");
      this->start_hello_(cmd.challenge);
      return;
    case bleloc_v1_Command_Action_REBOOT:
      this->send_ack_(h.seq, bleloc_v1_Ack_Result_OK, nullptr);
      ESP_LOGI(TAG, "Restart requested by the server");
      this->set_timeout("reboot", 500, []() { App.safe_reboot(); });
      return;
    case bleloc_v1_Command_Action_IDENTIFY:
      if (!this->has_identify_) {
        this->send_ack_(h.seq, bleloc_v1_Ack_Result_UNSUPPORTED, "no on_identify");
        return;
      }
      this->send_ack_(h.seq, bleloc_v1_Ack_Result_OK, nullptr);
      this->identify_trigger_.trigger(cmd.identify_s ? cmd.identify_s : 10);
      return;
    case bleloc_v1_Command_Action_ENROLL_STOP:
      this->send_ack_(h.seq, bleloc_v1_Ack_Result_OK, nullptr);
      return;
    case bleloc_v1_Command_Action_OTA_UPDATE:
      this->send_ack_(h.seq, bleloc_v1_Ack_Result_UNSUPPORTED, "update via ESPHome");
      return;
    default:
      // Pairing, enrollment and tracker sounds need their own BLE connections; the
      // server sends them only to BLE-Loc firmware nodes.
      this->send_ack_(h.seq, bleloc_v1_Ack_Result_UNSUPPORTED, "not on ESPHome");
      return;
  }
}

void BleLocNode::session_confirmed_() {
  this->hello_.used = false;
  this->hello_.retry.stop();
  if (this->state_ != State::Connected) {
    char ip[16];
    inet_ntoa_r(this->server_.sin_addr, ip, sizeof(ip));
    ESP_LOGI(TAG, "Connected to the BLE-Loc server %s:%u (boot %" PRIu32 ")", ip, ntohs(this->server_.sin_port),
             this->boot_count_);
    this->state_ = State::Connected;
    this->next_heartbeat_ = millis();
  }
  this->backoff_ms_ = kMinBackoffMs;
  this->last_server_rx_ = millis();
}

void BleLocNode::enter_backoff_() {
  this->state_ = State::Backoff;
  this->batch_.clear();
  this->backoff_until_ = millis() + this->backoff_ms_;
  ESP_LOGD(TAG, "Retrying in %" PRIu32 " ms", this->backoff_ms_);
  this->backoff_ms_ = this->backoff_ms_ * 2 > kMaxBackoffMs ? kMaxBackoffMs : this->backoff_ms_ * 2;
}

// ---------------------------------------------------------------- main loop

void BleLocNode::loop() {
  this->apply_adoption_();
  const bool up = network::is_connected();
  if (up)
    this->announce_();

  if (!up || !this->has_key_()) {
    if (this->state_ != State::WaitNetwork) {
      if (!up)
        ESP_LOGW(TAG, "Network down");
      this->restart_link_();
    }
    return;
  }

  const uint32_t now = millis();
  switch (this->state_) {
    case State::WaitNetwork:
      this->state_ = State::Resolving;
      [[fallthrough]];
    case State::Resolving:
      if (this->search_running_()) {
        if (this->poll_resolve_()) {
          this->start_hello_(0);
        } else if (!this->search_running_()) {
          this->enter_backoff_();  // the mDNS search ended without a server
        }
        return;
      }
      if (!this->open_socket_()) {
        this->enter_backoff_();
        return;
      }
      if (this->start_resolve_()) {
        this->start_hello_(0);
      } else if (!this->search_running_()) {
        this->enter_backoff_();
      }
      return;
    case State::Backoff:
      if (::bleloc::time_reached(now, this->backoff_until_))
        this->state_ = State::Resolving;
      return;
    case State::Hello:
    case State::Connected:
      break;
  }

  this->receive_all_();
  if (this->state_ == State::Connected) {
    const Settings &s = this->settings_;
    if (!this->batch_.empty() && now - this->batch_.first_rx_ms() >= s.flush_interval_ms)
      this->flush_();
    if (::bleloc::time_reached(now, this->next_heartbeat_)) {
      this->send_heartbeat_();
      this->next_heartbeat_ = now + s.heartbeat_interval_s * 1000;
      this->table_.expire(now, s.forget_ms);
    }
    if (!this->hello_.used && now - this->last_server_rx_ > kSessionRefreshMs)
      this->start_hello_(0);
  }
  this->service_pending_(this->hello_, now);
}

}  // namespace esphome::bleloc_esphome
