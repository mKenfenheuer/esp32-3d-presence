// SPDX-License-Identifier: Apache-2.0
#include "enroll.h"

#include <atomic>
#include <cstdio>
#include <cstring>

#include "ble_scanner.h"
#include "esp_log.h"
#include "esp_timer.h"
#include "host/ble_hs.h"
#include "host/ble_store.h"
#include "irk.h"
#include "services/gap/ble_svc_gap.h"
#include "util.h"

static const char* TAG = "enroll";

namespace enroll {
namespace {

constexpr uint16_t kAppearanceKeyboard = 0x03C1;
constexpr uint16_t kUuidHidService = 0x1812;
constexpr uint16_t kUuidDeviceInfo = 0x180A;
constexpr uint16_t kUuidBattery = 0x180F;
// Longest name that still fits into the advertising packet next to flags,
// appearance and the HID service UUID (31 - 3 - 4 - 4 - 2 bytes).
constexpr size_t kMaxAdvName = 18;

std::atomic<bool> s_active{false};
bool s_central = false;  // pairing started by the node (PAIR command) instead of the phone
Callback s_callback = nullptr;
FailCallback s_fail = nullptr;
uint16_t s_conn = BLE_HS_CONN_HANDLE_NONE;
bool s_done = false;
ble_addr_t s_peer = {};
char s_name[33] = "BLE-Loc Enroll";
esp_timer_handle_t s_timeout_timer = nullptr;
esp_timer_handle_t s_finish_timer = nullptr;

// ---------------------------------------------------------------- GATT (HID over GATT)
// Reading the report map or the report needs an encrypted link, which makes
// the phone pair and distribute its keys.

struct Blob {
  const uint8_t* data;
  uint16_t len;
};

const uint8_t kHidInfo[4] = {0x11, 0x01, 0x00, 0x02};  // HID 1.11, no country, normally connectable
const uint8_t kReportMap[] = {
    0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01,  // Generic Desktop, Keyboard, Report ID 1
    0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x08,
    0x81, 0x02,                                      // modifier byte
    0x95, 0x01, 0x75, 0x08, 0x81, 0x01,              // reserved byte
    0x95, 0x06, 0x75, 0x08, 0x15, 0x00, 0x25, 0x65, 0x05, 0x07, 0x19, 0x00, 0x29, 0x65,
    0x81, 0x00,                                      // six key codes
    0xC0};
const uint8_t kReport[8] = {0};
const uint8_t kReportRef[2] = {0x01, 0x01};  // report id 1, input
uint8_t s_protocol_mode = 0x01;               // report protocol

const Blob kHidInfoBlob = {kHidInfo, sizeof(kHidInfo)};
const Blob kReportMapBlob = {kReportMap, sizeof(kReportMap)};
const Blob kReportBlob = {kReport, sizeof(kReport)};
const Blob kReportRefBlob = {kReportRef, sizeof(kReportRef)};
const Blob kProtocolModeBlob = {&s_protocol_mode, 1};

// HID over GATT requires the Device Information Service with a PnP ID and the
// Battery Service; iOS and Android expect both from a keyboard.
const uint8_t kManufacturer[] = {'B', 'L', 'E', '-', 'L', 'o', 'c'};
const uint8_t kPnpId[7] = {0x02, 0x3A, 0x30, 0x01, 0x00, 0x00, 0x01};  // USB-IF, Espressif VID 0x303A, PID 1, v1.0
const uint8_t kBatteryLevel[1] = {100};
const Blob kManufacturerBlob = {kManufacturer, sizeof(kManufacturer)};
const Blob kPnpIdBlob = {kPnpId, sizeof(kPnpId)};
const Blob kBatteryBlob = {kBatteryLevel, sizeof(kBatteryLevel)};

int access_blob(uint16_t, uint16_t, ble_gatt_access_ctxt* ctxt, void* arg) {
  const Blob* blob = static_cast<const Blob*>(arg);
  switch (ctxt->op) {
    case BLE_GATT_ACCESS_OP_READ_CHR:
    case BLE_GATT_ACCESS_OP_READ_DSC:
      return os_mbuf_append(ctxt->om, blob->data, blob->len) == 0 ? 0 : BLE_ATT_ERR_INSUFFICIENT_RES;
    case BLE_GATT_ACCESS_OP_WRITE_CHR:
      return 0;  // control point and protocol mode writes are accepted and ignored
    default:
      return BLE_ATT_ERR_UNLIKELY;
  }
}

ble_uuid16_t uuid16(uint16_t value) {
  ble_uuid16_t u;
  u.u.type = BLE_UUID_TYPE_16;
  u.value = value;
  return u;
}

ble_uuid16_t s_uuid_service, s_uuid_info, s_uuid_map, s_uuid_report, s_uuid_mode, s_uuid_ctrl, s_uuid_ref;
ble_uuid16_t s_uuid_dis, s_uuid_manufacturer, s_uuid_pnp, s_uuid_bas, s_uuid_battery;
ble_gatt_dsc_def s_report_dscs[2];
ble_gatt_chr_def s_chrs[6];
ble_gatt_chr_def s_dis_chrs[3];
ble_gatt_chr_def s_bas_chrs[2];
ble_gatt_svc_def s_svcs[4];

void build_services() {
  s_uuid_service = uuid16(kUuidHidService);
  s_uuid_info = uuid16(0x2A4A);
  s_uuid_map = uuid16(0x2A4B);
  s_uuid_report = uuid16(0x2A4D);
  s_uuid_mode = uuid16(0x2A4E);
  s_uuid_ctrl = uuid16(0x2A4C);
  s_uuid_ref = uuid16(0x2908);

  std::memset(s_report_dscs, 0, sizeof(s_report_dscs));
  s_report_dscs[0].uuid = &s_uuid_ref.u;
  s_report_dscs[0].att_flags = BLE_ATT_F_READ | BLE_ATT_F_READ_ENC;
  s_report_dscs[0].access_cb = access_blob;
  s_report_dscs[0].arg = const_cast<Blob*>(&kReportRefBlob);

  std::memset(s_chrs, 0, sizeof(s_chrs));
  s_chrs[0].uuid = &s_uuid_info.u;
  s_chrs[0].access_cb = access_blob;
  s_chrs[0].arg = const_cast<Blob*>(&kHidInfoBlob);
  s_chrs[0].flags = BLE_GATT_CHR_F_READ;

  s_chrs[1].uuid = &s_uuid_map.u;
  s_chrs[1].access_cb = access_blob;
  s_chrs[1].arg = const_cast<Blob*>(&kReportMapBlob);
  s_chrs[1].flags = BLE_GATT_CHR_F_READ | BLE_GATT_CHR_F_READ_ENC;

  s_chrs[2].uuid = &s_uuid_report.u;
  s_chrs[2].access_cb = access_blob;
  s_chrs[2].arg = const_cast<Blob*>(&kReportBlob);
  s_chrs[2].descriptors = s_report_dscs;
  s_chrs[2].flags = BLE_GATT_CHR_F_READ | BLE_GATT_CHR_F_READ_ENC | BLE_GATT_CHR_F_NOTIFY;

  s_chrs[3].uuid = &s_uuid_mode.u;
  s_chrs[3].access_cb = access_blob;
  s_chrs[3].arg = const_cast<Blob*>(&kProtocolModeBlob);
  s_chrs[3].flags = BLE_GATT_CHR_F_READ | BLE_GATT_CHR_F_WRITE_NO_RSP;

  s_chrs[4].uuid = &s_uuid_ctrl.u;
  s_chrs[4].access_cb = access_blob;
  s_chrs[4].arg = const_cast<Blob*>(&kHidInfoBlob);
  s_chrs[4].flags = BLE_GATT_CHR_F_WRITE_NO_RSP;
  // s_chrs[5] stays zero: terminator

  s_uuid_dis = uuid16(kUuidDeviceInfo);
  s_uuid_manufacturer = uuid16(0x2A29);
  s_uuid_pnp = uuid16(0x2A50);
  std::memset(s_dis_chrs, 0, sizeof(s_dis_chrs));
  s_dis_chrs[0].uuid = &s_uuid_manufacturer.u;
  s_dis_chrs[0].access_cb = access_blob;
  s_dis_chrs[0].arg = const_cast<Blob*>(&kManufacturerBlob);
  s_dis_chrs[0].flags = BLE_GATT_CHR_F_READ;
  s_dis_chrs[1].uuid = &s_uuid_pnp.u;
  s_dis_chrs[1].access_cb = access_blob;
  s_dis_chrs[1].arg = const_cast<Blob*>(&kPnpIdBlob);
  s_dis_chrs[1].flags = BLE_GATT_CHR_F_READ;

  s_uuid_bas = uuid16(kUuidBattery);
  s_uuid_battery = uuid16(0x2A19);
  std::memset(s_bas_chrs, 0, sizeof(s_bas_chrs));
  s_bas_chrs[0].uuid = &s_uuid_battery.u;
  s_bas_chrs[0].access_cb = access_blob;
  s_bas_chrs[0].arg = const_cast<Blob*>(&kBatteryBlob);
  s_bas_chrs[0].flags = BLE_GATT_CHR_F_READ | BLE_GATT_CHR_F_NOTIFY;

  std::memset(s_svcs, 0, sizeof(s_svcs));
  s_svcs[0].type = BLE_GATT_SVC_TYPE_PRIMARY;
  s_svcs[0].uuid = &s_uuid_service.u;
  s_svcs[0].characteristics = s_chrs;
  s_svcs[1].type = BLE_GATT_SVC_TYPE_PRIMARY;
  s_svcs[1].uuid = &s_uuid_dis.u;
  s_svcs[1].characteristics = s_dis_chrs;
  s_svcs[2].type = BLE_GATT_SVC_TYPE_PRIMARY;
  s_svcs[2].uuid = &s_uuid_bas.u;
  s_svcs[2].characteristics = s_bas_chrs;
  // s_svcs[3] stays zero: terminator
}

// ---------------------------------------------------------------- GAP

int gap_event(ble_gap_event* ev, void*);

int start_advertising() {
  ble_hs_adv_fields fields = {};
  fields.flags = BLE_HS_ADV_F_DISC_GEN | BLE_HS_ADV_F_BREDR_UNSUP;
  fields.appearance = kAppearanceKeyboard;
  fields.appearance_is_present = 1;
  ble_uuid16_t svc = uuid16(kUuidHidService);
  fields.uuids16 = &svc;
  fields.num_uuids16 = 1;
  fields.uuids16_is_complete = 1;
  // The name goes into the advertising packet itself: the Bluetooth list of
  // a phone does not always wait for the scan response.
  const size_t name_len = std::strlen(s_name);
  fields.name = reinterpret_cast<const uint8_t*>(s_name);
  fields.name_len = static_cast<uint8_t>(name_len > kMaxAdvName ? kMaxAdvName : name_len);
  fields.name_is_complete = name_len <= kMaxAdvName ? 1 : 0;
  int rc = ble_gap_adv_set_fields(&fields);
  if (rc != 0) return rc;

  ble_hs_adv_fields rsp = {};
  rsp.name = reinterpret_cast<const uint8_t*>(s_name);
  rsp.name_len = static_cast<uint8_t>(std::strlen(s_name));
  rsp.name_is_complete = 1;
  rc = ble_gap_adv_rsp_set_fields(&rsp);
  if (rc != 0) return rc;

  ble_gap_adv_params ap = {};
  ap.conn_mode = BLE_GAP_CONN_MODE_UND;
  ap.disc_mode = BLE_GAP_DISC_MODE_GEN;
  ap.itvl_min = 48;  // 30 ms: quick to find in the phone's Bluetooth list
  ap.itvl_max = 80;
  return ble_gap_adv_start(ble::own_addr_type(), nullptr, BLE_HS_FOREVER, &ap, gap_event, nullptr);
}

/// Reports why a pairing as central ended without a key (once).
void report_failure(const char* fmt, int code) {
  if (!s_central || s_done || !s_fail) return;
  char text[48];
  snprintf(text, sizeof(text), fmt, code);
  ESP_LOGW(TAG, "pairing failed: %s", text);
  FailCallback cb = s_fail;
  s_fail = nullptr;
  cb(text);
}

void finish(void*) {
  if (s_conn != BLE_HS_CONN_HANDLE_NONE) ble_gap_terminate(s_conn, BLE_ERR_REM_USER_CONN_TERM);
  stop();
}

void on_encrypted(uint16_t conn) {
  ble_gap_conn_desc desc;
  if (ble_gap_conn_find(conn, &desc) != 0) return;
  ble_store_key_sec key = {};
  key.peer_addr = desc.peer_id_addr;
  ble_store_value_sec value = {};
  if (ble_store_read_peer_sec(&key, &value) != 0 || !value.irk_present) {
    ESP_LOGW(TAG, "peer bonded without IRK (no private address in use?)");
    if (s_central) {
      // A device with a fixed address: report its address, the server tracks it by that.
      uint8_t addr[6];
      bleloc::reverse_bytes(desc.peer_id_addr.val, addr, 6);
      s_peer = desc.peer_id_addr;
      s_done = true;
      if (s_callback) s_callback(nullptr, addr);
      esp_timer_start_once(s_finish_timer, 500 * 1000);
    }
    return;
  }
  uint8_t irk[16];
  uint8_t addr[6];
  bleloc::reverse_bytes(value.irk, irk, 16);  // NimBLE stores keys LSB first
  bleloc::reverse_bytes(desc.peer_id_addr.val, addr, 6);
  s_peer = desc.peer_id_addr;
  s_done = true;
  ESP_LOGI(TAG, "IRK received from %02x:%02x:%02x:%02x:%02x:%02x", addr[0], addr[1], addr[2], addr[3],
           addr[4], addr[5]);
  if (s_callback) s_callback(irk, addr);
  // Give the phone a moment to finish its GATT reads, then disconnect.
  esp_timer_start_once(s_finish_timer, 2000 * 1000);
}

int gap_event(ble_gap_event* ev, void*) {
  switch (ev->type) {
    case BLE_GAP_EVENT_CONNECT:
      ESP_LOGI(TAG, "connect, status %d", ev->connect.status);
      if (ev->connect.status == 0) {
        s_conn = ev->connect.conn_handle;
        // As central this starts pairing; the device shows its pairing prompt.
        const int rc = ble_gap_security_initiate(s_conn);
        if (rc != 0) ESP_LOGW(TAG, "security request failed: %d", rc);
      } else if (s_central) {
        report_failure("connect %d", ev->connect.status);
        stop();
      } else if (s_active) {
        start_advertising();
      }
      return 0;
    case BLE_GAP_EVENT_DISCONNECT:
      ESP_LOGI(TAG, "disconnect, reason 0x%x", ev->disconnect.reason);
      s_conn = BLE_HS_CONN_HANDLE_NONE;
      if (s_done) ble_store_util_delete_peer(&s_peer);
      if (s_central) {
        report_failure("disconnected 0x%x", ev->disconnect.reason);
        stop();
      } else if (!s_done && s_active) {
        start_advertising();
      }
      return 0;
    case BLE_GAP_EVENT_ENC_CHANGE:
      ESP_LOGI(TAG, "encryption change, status %d", ev->enc_change.status);
      if (ev->enc_change.status == 0) {
        on_encrypted(ev->enc_change.conn_handle);
      } else if (s_central && s_conn != BLE_HS_CONN_HANDLE_NONE) {
        report_failure("rejected %d", ev->enc_change.status);
        ble_gap_terminate(s_conn, BLE_ERR_REM_USER_CONN_TERM);  // declined on the device
      }
      return 0;
    case BLE_GAP_EVENT_REPEAT_PAIRING: {
      ble_gap_conn_desc desc;
      if (ble_gap_conn_find(ev->repeat_pairing.conn_handle, &desc) == 0)
        ble_store_util_delete_peer(&desc.peer_id_addr);
      return BLE_GAP_REPEAT_PAIRING_RETRY;
    }
    case BLE_GAP_EVENT_ADV_COMPLETE:
      return 0;
    default:
      return 0;
  }
}

void on_timeout(void*) {
  ESP_LOGI(TAG, "enrollment timed out");
  report_failure("timeout %d", 0);
  stop();
}

}  // namespace

void init() {
  build_services();
  int rc = ble_gatts_count_cfg(s_svcs);
  if (rc == 0) rc = ble_gatts_add_svcs(s_svcs);
  if (rc != 0) ESP_LOGE(TAG, "GATT registration failed: %d", rc);
  ble_svc_gap_device_appearance_set(kAppearanceKeyboard);

  ble_hs_cfg.sm_io_cap = BLE_SM_IO_CAP_NO_IO;
  ble_hs_cfg.sm_bonding = 1;
  ble_hs_cfg.sm_mitm = 0;
  ble_hs_cfg.sm_sc = 1;
  ble_hs_cfg.sm_our_key_dist = BLE_SM_PAIR_KEY_DIST_ENC | BLE_SM_PAIR_KEY_DIST_ID;
  ble_hs_cfg.sm_their_key_dist = BLE_SM_PAIR_KEY_DIST_ENC | BLE_SM_PAIR_KEY_DIST_ID;

  esp_timer_create_args_t args = {};
  args.callback = on_timeout;
  args.name = "enroll_timeout";
  esp_timer_create(&args, &s_timeout_timer);
  args.callback = finish;
  args.name = "enroll_finish";
  esp_timer_create(&args, &s_finish_timer);
}

esp_err_t pair(const uint8_t address[6], uint8_t address_type, uint32_t timeout_s, Callback cb, FailCallback fail) {
  if (!ble::synced()) return ESP_ERR_INVALID_STATE;
  if (s_active) stop();
  s_callback = cb;
  s_fail = fail;
  s_done = false;
  s_central = true;
  s_active = true;
  ble_addr_t peer = {};
  peer.type = address_type ? BLE_ADDR_RANDOM : BLE_ADDR_PUBLIC;
  bleloc::reverse_bytes(address, peer.val, 6);
  // NimBLE refuses to connect while discovery runs, and the advertising slot
  // is not needed either.
  ble::pause_scan(true);
  ble::suspend_beacon(true);
  const int rc = ble_gap_connect(ble::own_addr_type(), &peer, 15000, nullptr, gap_event, nullptr);
  if (rc != 0) {
    ESP_LOGE(TAG, "connect failed: %d", rc);
    stop();
    return ESP_FAIL;
  }
  esp_timer_stop(s_timeout_timer);
  esp_timer_start_once(s_timeout_timer, uint64_t(timeout_s ? timeout_s : 60) * 1000000);
  ESP_LOGI(TAG, "pairing with %02x:%02x:%02x:%02x:%02x:%02x", address[0], address[1], address[2], address[3],
           address[4], address[5]);
  return ESP_OK;
}

esp_err_t start(const char* name, uint32_t timeout_s, Callback cb) {
  if (!ble::synced()) return ESP_ERR_INVALID_STATE;
  if (s_active) stop();
  s_central = false;
  copy_str(s_name, sizeof(s_name), (name && name[0]) ? name : "BLE-Loc Enroll");
  s_callback = cb;
  s_done = false;
  ble_svc_gap_device_name_set(s_name);
  ble::suspend_beacon(true);
  s_active = true;
  const int rc = start_advertising();
  if (rc != 0) {
    ESP_LOGE(TAG, "advertising failed: %d", rc);
    s_active = false;
    ble::suspend_beacon(false);
    return ESP_FAIL;
  }
  esp_timer_stop(s_timeout_timer);
  esp_timer_start_once(s_timeout_timer, uint64_t(timeout_s ? timeout_s : 120) * 1000000);
  ESP_LOGI(TAG, "enrollment open as \"%s\" for %lu s", s_name,
           static_cast<unsigned long>(timeout_s ? timeout_s : 120));
  return ESP_OK;
}

void stop() {
  if (!s_active) return;
  s_active = false;
  esp_timer_stop(s_timeout_timer);
  if (s_central) {
    if (ble_gap_conn_active()) ble_gap_conn_cancel();
  } else {
    ble_gap_adv_stop();
  }
  if (s_conn != BLE_HS_CONN_HANDLE_NONE) ble_gap_terminate(s_conn, BLE_ERR_REM_USER_CONN_TERM);
  ble_svc_gap_device_name_set("BLE-Loc");
  ble::suspend_beacon(false);
  if (s_central) {
    s_central = false;
    ble::pause_scan(false);
  }
  ESP_LOGI(TAG, "enrollment closed");
}

bool active() { return s_active; }

}  // namespace enroll
