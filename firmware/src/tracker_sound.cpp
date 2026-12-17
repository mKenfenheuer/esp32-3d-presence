// SPDX-License-Identifier: Apache-2.0
#include "tracker_sound.h"

#include <atomic>
#include <cstdarg>
#include <cstdio>
#include <cstring>

#include "ble_scanner.h"
#include "device_id.h"
#include "enroll.h"
#include "esp_log.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/semphr.h"
#include "host/ble_hs.h"
#include "host/ble_store.h"
#include "irk.h"

static const char* TAG = "sound";

namespace tracker_sound {
namespace {

constexpr int32_t kConnectTimeoutMs = 10000;
constexpr uint64_t kResponseTimeoutUs = 3000ULL * 1000;
constexpr uint64_t kNoResponseDelayUs = 500ULL * 1000;  // lets a write without response leave before the disconnect
constexpr uint64_t kWatchdogUs = 25000ULL * 1000;
constexpr uint16_t kUuidCccd = 0x2902;
constexpr uint16_t kDultSoundStart = 0x0300;
constexpr uint16_t kDultCommandResponse = 0x0302;
constexpr uint8_t kTrackerAppleFindMy = 1;  // TrackerNetwork value

// 128-bit UUIDs: BLE_UUID128_INIT takes the bytes LSB first, the printed form reversed.
// DULT non-owner service 15190001-12F4-C226-88ED-2AC5579F2A85 and its control point
// 8E0C0001-1D68-FB92-BF61-48377421680E (Google Find Hub and other DULT trackers).
const ble_uuid128_t kDultService = BLE_UUID128_INIT(0x85, 0x2A, 0x9F, 0x57, 0xC5, 0x2A, 0xED, 0x88, 0x26, 0xC2,
                                                    0xF4, 0x12, 0x01, 0x00, 0x19, 0x15);
const ble_uuid128_t kDultControl = BLE_UUID128_INIT(0x0E, 0x68, 0x21, 0x74, 0x37, 0x48, 0x61, 0xBF, 0x92, 0xFB,
                                                    0x68, 0x1D, 0x01, 0x00, 0x0C, 0x8E);
// AirTag 7DFC9000-7D1C-4951-86AA-8D9728F8D66C, sound characteristic 7DFC9001-...
const ble_uuid128_t kAirTagService = BLE_UUID128_INIT(0x6C, 0xD6, 0xF8, 0x28, 0x97, 0x8D, 0xAA, 0x86, 0x51, 0x49,
                                                      0x1C, 0x7D, 0x00, 0x90, 0xFC, 0x7D);
const ble_uuid128_t kAirTagSound = BLE_UUID128_INIT(0x6C, 0xD6, 0xF8, 0x28, 0x97, 0x8D, 0xAA, 0x86, 0x51, 0x49,
                                                    0x1C, 0x7D, 0x01, 0x90, 0xFC, 0x7D);
// Find My third-party accessory: service 0xFD44, control point 4F860003-943B-49EF-BED4-2F730304427A.
const ble_uuid16_t kAccessoryService = BLE_UUID16_INIT(0xFD44);
const ble_uuid128_t kAccessoryControl = BLE_UUID128_INIT(0x7A, 0x42, 0x04, 0x03, 0x73, 0x2F, 0xD4, 0xBE, 0xEF,
                                                         0x49, 0x3B, 0x94, 0x03, 0x00, 0x86, 0x4F);

enum Method : uint8_t { kDult, kAirTag, kAccessory, kMethodCount };

struct Target {
  const ble_uuid_t* service;
  const ble_uuid_t* chr;
  const char* name;
};
const Target kTargets[kMethodCount] = {
    {&kDultService.u, &kDultControl.u, "DULT"},
    {&kAirTagService.u, &kAirTagSound.u, "AirTag"},
    {&kAccessoryService.u, &kAccessoryControl.u, "Find My accessory"},
};

struct Range {
  uint16_t start;  // 0: service not found
  uint16_t end;
};

// Session state. NimBLE callbacks (host task), the timers (esp_timer task) and
// start() (transport task) all take s_lock; NimBLE runs our callbacks without
// its own lock, so this cannot deadlock against it.
SemaphoreHandle_t s_lock = nullptr;
esp_timer_handle_t s_watchdog = nullptr;
esp_timer_handle_t s_step_timer = nullptr;  // DULT response timeout, delayed disconnect
std::atomic<bool> s_active{false};
bool s_done = false;        // final state reported, only the disconnect is left
bool s_connecting = false;
uint16_t s_conn = BLE_HS_CONN_HANDLE_NONE;
ble_addr_t s_peer = {};
char s_addr_hex[13] = "";
uint8_t s_order[kMethodCount] = {kDult, kAirTag, kAccessory};
uint8_t s_next = 0;         // next entry of s_order to try
Method s_method = kDult;
Range s_svc[kMethodCount] = {};
uint16_t s_chr_val = 0;
uint16_t s_chr_end = 0;
bool s_chr_end_open = false;  // waiting for the next characteristic to bound the descriptors
uint8_t s_chr_props = 0;
uint16_t s_cccd = 0;

// Status for the heartbeat, read by the transport task.
portMUX_TYPE s_status_mux = portMUX_INITIALIZER_UNLOCKED;
char s_status[48] = "";  // Heartbeat.action_status max_size
std::atomic<bool> s_changed{false};

class Lock {
 public:
  Lock() { xSemaphoreTakeRecursive(s_lock, portMAX_DELAY); }
  ~Lock() { xSemaphoreGiveRecursive(s_lock); }
  Lock(const Lock&) = delete;
  Lock& operator=(const Lock&) = delete;
};

__attribute__((format(printf, 1, 2))) void set_state(const char* fmt, ...) {
  char state[24];
  va_list args;
  va_start(args, fmt);
  vsnprintf(state, sizeof(state), fmt, args);
  va_end(args);
  char text[sizeof(s_status)];
  snprintf(text, sizeof(text), "sound %s %s", s_addr_hex, state);
  ESP_LOGI(TAG, "%s", text);
  portENTER_CRITICAL(&s_status_mux);
  std::memcpy(s_status, text, sizeof(s_status));
  portEXIT_CRITICAL(&s_status_mux);
  s_changed = true;
}

// Ends the session: scanning and the beacon run again. Safe to call twice.
void cleanup() {
  if (!s_active) return;
  esp_timer_stop(s_watchdog);
  esp_timer_stop(s_step_timer);
  s_conn = BLE_HS_CONN_HANDLE_NONE;
  s_connecting = false;
  ble::suspend_beacon(false);
  ble::pause_scan(false);
  s_active = false;
}

// Drops the link; cleanup follows with the DISCONNECT event.
void disconnect() {
  if (s_conn != BLE_HS_CONN_HANDLE_NONE) {
    if (ble_gap_terminate(s_conn, BLE_ERR_REM_USER_CONN_TERM) == 0) return;
  } else if (s_connecting) {
    ble_gap_conn_cancel();
  }
  cleanup();
}

__attribute__((format(printf, 1, 2))) void finish(const char* fmt, ...) {
  if (s_done) return;
  s_done = true;
  esp_timer_stop(s_step_timer);
  char state[24];
  va_list args;
  va_start(args, fmt);
  vsnprintf(state, sizeof(state), fmt, args);
  va_end(args);
  set_state("%s", state);
  disconnect();
}

// ---------------------------------------------------------------- GATT steps

int on_written(uint16_t conn, const ble_gatt_error* error, ble_gatt_attr*, void*) {
  Lock lock;
  if (conn != s_conn || s_done || error->status == BLE_HS_ENOTCONN) return 0;
  if (error->status != 0) {
    finish("write %d", error->status);
  } else if (s_method == kDult) {
    esp_timer_start_once(s_step_timer, kResponseTimeoutUs);  // Command_Response indication follows
  } else {
    finish("ok");
  }
  return 0;
}

void write_command() {
  static const uint8_t kDultStart[2] = {0x00, 0x03};  // Sound_Start 0x0300 LE, no operands
  static const uint8_t kAirTagStart[1] = {0xAF};
  static const uint8_t kAccessoryStart[3] = {0x01, 0x00, 0x03};
  const uint8_t* data = kDultStart;
  uint16_t len = sizeof(kDultStart);
  if (s_method == kAirTag) {
    data = kAirTagStart;
    len = sizeof(kAirTagStart);
  } else if (s_method == kAccessory) {
    data = kAccessoryStart;
    len = sizeof(kAccessoryStart);
  }
  ESP_LOGI(TAG, "%s: start sound", kTargets[s_method].name);
  // DULT requires a write with response; the others fall back to a write
  // without response if the characteristic only allows that.
  const bool no_rsp = s_method != kDult && (s_chr_props & BLE_GATT_CHR_PROP_WRITE_NO_RSP) &&
                      !(s_chr_props & BLE_GATT_CHR_PROP_WRITE);
  int rc;
  if (no_rsp) {
    rc = ble_gattc_write_no_rsp_flat(s_conn, s_chr_val, data, len);
    if (rc == 0) {
      s_done = true;
      set_state("ok");
      esp_timer_start_once(s_step_timer, kNoResponseDelayUs);
      return;
    }
  } else {
    rc = ble_gattc_write_flat(s_conn, s_chr_val, data, len, on_written, nullptr);
    if (rc == 0) return;
  }
  if (rc != BLE_HS_ENOTCONN) finish("write %d", rc);
}

int on_subscribed(uint16_t conn, const ble_gatt_error* error, ble_gatt_attr*, void*) {
  Lock lock;
  if (conn != s_conn || s_done || error->status == BLE_HS_ENOTCONN) return 0;
  // Without the indication the sound may still start; the response then times out.
  if (error->status != 0) ESP_LOGW(TAG, "subscribing failed: %d", error->status);
  write_command();
  return 0;
}

int on_descriptor(uint16_t conn, const ble_gatt_error* error, uint16_t, const ble_gatt_dsc* dsc, void*) {
  Lock lock;
  if (conn != s_conn || s_done || error->status == BLE_HS_ENOTCONN) return 0;
  if (error->status == 0) {
    if (s_cccd == 0 && ble_uuid_u16(&dsc->uuid.u) == kUuidCccd) s_cccd = dsc->handle;
    return 0;
  }
  if (s_cccd != 0) {
    static const uint8_t kIndicate[2] = {0x02, 0x00};
    const int rc = ble_gattc_write_flat(s_conn, s_cccd, kIndicate, sizeof(kIndicate), on_subscribed, nullptr);
    if (rc == 0 || rc == BLE_HS_ENOTCONN) return 0;
    ESP_LOGW(TAG, "subscribing failed: %d", rc);
  }
  write_command();
  return 0;
}

void try_next();

int on_characteristic(uint16_t conn, const ble_gatt_error* error, const ble_gatt_chr* chr, void*) {
  Lock lock;
  if (conn != s_conn || s_done || error->status == BLE_HS_ENOTCONN) return 0;
  if (error->status == 0) {
    if (s_chr_val == 0) {
      if (ble_uuid_cmp(&chr->uuid.u, kTargets[s_method].chr) == 0) {
        s_chr_val = chr->val_handle;
        s_chr_props = chr->properties;
        s_chr_end_open = true;
      }
    } else if (s_chr_end_open) {
      s_chr_end = chr->def_handle - 1;
      s_chr_end_open = false;
    }
    return 0;
  }
  if (s_chr_val == 0) {
    try_next();
    return 0;
  }
  if (s_method == kDult && s_chr_end > s_chr_val) {
    const int rc = ble_gattc_disc_all_dscs(s_conn, s_chr_val, s_chr_end, on_descriptor, nullptr);
    if (rc == 0 || rc == BLE_HS_ENOTCONN) return 0;
    ESP_LOGW(TAG, "descriptor discovery failed: %d", rc);
  }
  write_command();
  return 0;
}

// Tries the next service of s_order that the tracker offers.
void try_next() {
  while (s_next < kMethodCount) {
    const Method m = static_cast<Method>(s_order[s_next++]);
    if (s_svc[m].start == 0) continue;
    s_method = m;
    s_chr_val = 0;
    s_chr_props = 0;
    s_chr_end = s_svc[m].end;
    s_chr_end_open = false;
    s_cccd = 0;
    const int rc = ble_gattc_disc_all_chrs(s_conn, s_svc[m].start, s_svc[m].end, on_characteristic, nullptr);
    if (rc == 0 || rc == BLE_HS_ENOTCONN) return;
    ESP_LOGW(TAG, "characteristic discovery failed: %d", rc);
  }
  finish("no service");
}

int on_service(uint16_t conn, const ble_gatt_error* error, const ble_gatt_svc* svc, void*) {
  Lock lock;
  if (conn != s_conn || s_done || error->status == BLE_HS_ENOTCONN) return 0;
  if (error->status == 0) {
    for (int m = 0; m < kMethodCount; ++m) {
      if (ble_uuid_cmp(&svc->uuid.u, kTargets[m].service) == 0) s_svc[m] = {svc->start_handle, svc->end_handle};
    }
    return 0;
  }
  if (error->status != BLE_HS_EDONE) ESP_LOGW(TAG, "service discovery failed: %d", error->status);
  try_next();
  return 0;
}

void discover_services() {
  std::memset(s_svc, 0, sizeof(s_svc));
  s_next = 0;
  const int rc = ble_gattc_disc_all_svcs(s_conn, on_service, nullptr);
  if (rc == 0 || rc == BLE_HS_ENOTCONN) return;
  ESP_LOGW(TAG, "service discovery failed: %d", rc);
  finish("no service");
}

int on_mtu(uint16_t conn, const ble_gatt_error* error, uint16_t mtu, void*) {
  Lock lock;
  if (conn != s_conn || s_done || error->status == BLE_HS_ENOTCONN) return 0;
  if (error->status == 0) ESP_LOGI(TAG, "mtu %u", mtu);
  discover_services();  // a failed exchange keeps the default MTU, enough for these writes
  return 0;
}

// Command_Response: opcode 0x0302, the command opcode, status (all LE).
void on_dult_response(const os_mbuf* om) {
  uint8_t b[6];
  if (OS_MBUF_PKTLEN(om) < sizeof(b) || os_mbuf_copydata(om, 0, sizeof(b), b) != 0) return;
  const uint16_t opcode = uint16_t(b[0] | (b[1] << 8));
  const uint16_t command = uint16_t(b[2] | (b[3] << 8));
  const uint16_t status = uint16_t(b[4] | (b[5] << 8));
  if (opcode != kDultCommandResponse || command != kDultSoundStart) return;
  if (status == 0) {
    finish("ok");
  } else {
    finish("rejected 0x%04x", status);
  }
}

// ---------------------------------------------------------------- GAP and timers

int gap_event(ble_gap_event* ev, void*) {
  Lock lock;
  switch (ev->type) {
    case BLE_GAP_EVENT_CONNECT:
      if (!s_connecting) {
        // The session ended (watchdog) while the connection came up.
        if (ev->connect.status == 0) ble_gap_terminate(ev->connect.conn_handle, BLE_ERR_REM_USER_CONN_TERM);
        return 0;
      }
      s_connecting = false;
      if (ev->connect.status != 0) {
        finish("connect %d", ev->connect.status);
        return 0;
      }
      s_conn = ev->connect.conn_handle;
      ESP_LOGI(TAG, "connected");
      if (ble_gattc_exchange_mtu(s_conn, on_mtu, nullptr) != 0) discover_services();
      return 0;
    case BLE_GAP_EVENT_DISCONNECT:
      if (ev->disconnect.conn.conn_handle != s_conn) return 0;
      s_conn = BLE_HS_CONN_HANDLE_NONE;
      // NimBLE pairs on its own if the tracker sends a security request; keep no bond.
      ble_store_util_delete_peer(&ev->disconnect.conn.peer_id_addr);
      if (!s_done) finish("disconnected 0x%x", ev->disconnect.reason);
      cleanup();
      return 0;
    case BLE_GAP_EVENT_NOTIFY_RX:
      if (!s_done && s_method == kDult && ev->notify_rx.conn_handle == s_conn &&
          ev->notify_rx.attr_handle == s_chr_val) {
        on_dult_response(ev->notify_rx.om);
      }
      return 0;
    default:
      return 0;
  }
}

void on_step_timer(void*) {
  Lock lock;
  if (!s_active) return;
  if (s_done) {
    disconnect();
  } else {
    finish("timeout");  // no Command_Response
  }
}

void on_watchdog(void*) {
  Lock lock;
  if (!s_active) return;
  ESP_LOGW(TAG, "watchdog: giving up");
  if (!s_done) {
    s_done = true;
    set_state("timeout");
  }
  if (s_conn != BLE_HS_CONN_HANDLE_NONE) {
    ble_gap_terminate(s_conn, BLE_ERR_REM_USER_CONN_TERM);
  } else if (s_connecting) {
    ble_gap_conn_cancel();
  }
  cleanup();  // never wait for NimBLE here: scanning must resume
}

}  // namespace

void init() {
  s_lock = xSemaphoreCreateRecursiveMutex();
  esp_timer_create_args_t args = {};
  args.callback = on_watchdog;
  args.name = "sound_watchdog";
  esp_timer_create(&args, &s_watchdog);
  args.callback = on_step_timer;
  args.name = "sound_step";
  esp_timer_create(&args, &s_step_timer);
}

StartResult start(const uint8_t* address, size_t address_len, uint8_t address_type, uint8_t tracker) {
  if (!address || address_len != 6) return StartResult::Invalid;
  if (!s_lock || !ble::synced() || enroll::active()) return StartResult::Busy;
  Lock lock;
  if (s_active) return StartResult::Busy;
  s_active = true;
  s_done = false;
  s_conn = BLE_HS_CONN_HANDLE_NONE;
  s_method = kDult;
  bleloc::format_addr(address, s_addr_hex);
  s_peer = {};
  s_peer.type = address_type ? BLE_ADDR_RANDOM : BLE_ADDR_PUBLIC;
  bleloc::reverse_bytes(address, s_peer.val, 6);
  // The network from the measurement decides what to try first.
  if (tracker == kTrackerAppleFindMy) {
    s_order[0] = kAirTag;
    s_order[1] = kAccessory;
    s_order[2] = kDult;
  } else {
    s_order[0] = kDult;
    s_order[1] = kAirTag;
    s_order[2] = kAccessory;
  }
  set_state("started");
  // Like PAIR: NimBLE refuses to connect while discovery runs.
  ble::pause_scan(true);
  ble::suspend_beacon(true);
  esp_timer_start_once(s_watchdog, kWatchdogUs);
  s_connecting = true;
  const int rc = ble_gap_connect(ble::own_addr_type(), &s_peer, kConnectTimeoutMs, nullptr, gap_event, nullptr);
  if (rc != 0) {
    s_connecting = false;
    finish("connect %d", rc);
  }
  return StartResult::Started;
}

bool active() { return s_active; }

void status(char* out, size_t cap) {
  if (cap == 0) return;
  char copy[sizeof(s_status)];
  portENTER_CRITICAL(&s_status_mux);
  std::memcpy(copy, s_status, sizeof(copy));
  portEXIT_CRITICAL(&s_status_mux);
  copy[sizeof(copy) - 1] = 0;
  const size_t n = std::strlen(copy) < cap - 1 ? std::strlen(copy) : cap - 1;
  std::memcpy(out, copy, n);
  out[n] = 0;
}

bool take_changed() { return s_changed.exchange(false); }

}  // namespace tracker_sound
