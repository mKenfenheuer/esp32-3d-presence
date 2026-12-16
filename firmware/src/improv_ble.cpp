// SPDX-License-Identifier: Apache-2.0
#include "improv_ble.h"

#include <atomic>
#include <cstdio>
#include <cstring>

#include "app_config.h"
#include "config_store.h"
#include "esp_app_desc.h"
#include "esp_log.h"
#include "esp_system.h"
#include "freertos/FreeRTOS.h"
#include "freertos/queue.h"
#include "freertos/task.h"
#include "host/ble_hs.h"
#include "host/util/util.h"
#include "improv.h"
#include "led.h"
#include "network.h"
#include "nimble/nimble_port.h"
#include "nimble/nimble_port_freertos.h"
#include "services/gap/ble_svc_gap.h"
#include "services/gatt/ble_svc_gatt.h"
#include "util.h"
#include "webui.h"

static const char* TAG = "improv";

namespace improv_ble {
namespace {

using bleloc::improv::Error;
using bleloc::improv::State;

constexpr uint32_t kConnectTimeoutMs = 30 * 1000;

// 00467768-6228-2272-4663-27747826800x, least significant byte first.
ble_uuid128_t improv_uuid(uint8_t suffix) {
  ble_uuid128_t u = {};
  u.u.type = BLE_UUID_TYPE_128;
  const uint8_t bytes[16] = {suffix, 0x80, 0x26, 0x78, 0x74, 0x27, 0x63, 0x46,
                             0x72, 0x22, 0x28, 0x62, 0x68, 0x77, 0x46, 0x00};
  std::memcpy(u.value, bytes, 16);
  return u;
}

ble_uuid128_t s_uuid_service, s_uuid_state, s_uuid_error, s_uuid_rpc, s_uuid_result, s_uuid_caps;
ble_gatt_chr_def s_chrs[6];
ble_gatt_svc_def s_svcs[2];
uint16_t s_state_handle, s_error_handle, s_result_handle;

std::atomic<State> s_state{State::Authorized};
std::atomic<Error> s_error{Error::None};
uint8_t s_caps = 0;
uint8_t s_result[128];
size_t s_result_len = 0;
std::atomic<uint16_t> s_conn{BLE_HS_CONN_HANDLE_NONE};
uint8_t s_own_addr_type = BLE_OWN_ADDR_PUBLIC;
char s_name[20];
uint8_t s_node_id[6];

bleloc::improv::RpcBuffer s_rpc;  // only touched in the NimBLE host task
struct Request {
  uint8_t command;
  uint8_t len;
  uint8_t data[255];
};
QueueHandle_t s_requests = nullptr;

void start_advertising();

// ---------------------------------------------------------------- notifications

void notify(uint16_t handle, const uint8_t* data, size_t len) {
  const uint16_t conn = s_conn;
  if (conn == BLE_HS_CONN_HANDLE_NONE) return;
  os_mbuf* om = ble_hs_mbuf_from_flat(data, len);
  if (om) ble_gatts_notify_custom(conn, handle, om);
}

void set_state(State state) {
  s_state = state;
  const uint8_t v = uint8_t(state);
  notify(s_state_handle, &v, 1);
  if (s_conn == BLE_HS_CONN_HANDLE_NONE) start_advertising();  // refresh the service data
}

void set_error(Error error) {
  s_error = error;
  const uint8_t v = uint8_t(error);
  notify(s_error_handle, &v, 1);
}

void send_result(uint8_t command, const char* const* strings, size_t count) {
  s_result_len = bleloc::improv::build_result(command, strings, count, s_result, sizeof(s_result));
  if (s_result_len) notify(s_result_handle, s_result, s_result_len);
}

// ---------------------------------------------------------------- GATT

int access(uint16_t, uint16_t, ble_gatt_access_ctxt* ctxt, void* arg) {
  const auto which = reinterpret_cast<uintptr_t>(arg);
  if (ctxt->op == BLE_GATT_ACCESS_OP_READ_CHR) {
    uint8_t v = 0;
    switch (which) {
      case 1: v = uint8_t(s_state.load()); break;
      case 2: v = uint8_t(s_error.load()); break;
      case 4: return os_mbuf_append(ctxt->om, s_result, s_result_len) == 0 ? 0 : BLE_ATT_ERR_INSUFFICIENT_RES;
      case 5: v = s_caps; break;
      default: return BLE_ATT_ERR_UNLIKELY;
    }
    return os_mbuf_append(ctxt->om, &v, 1) == 0 ? 0 : BLE_ATT_ERR_INSUFFICIENT_RES;
  }
  if (ctxt->op == BLE_GATT_ACCESS_OP_WRITE_CHR && which == 3) {
    uint8_t buf[260];
    uint16_t len = 0;
    if (ble_hs_mbuf_to_flat(ctxt->om, buf, sizeof(buf), &len) != 0) return BLE_ATT_ERR_INVALID_ATTR_VALUE_LEN;
    switch (s_rpc.add(buf, len)) {
      case bleloc::improv::RpcBuffer::Result::Incomplete:
        break;
      case bleloc::improv::RpcBuffer::Result::Invalid:
        set_error(Error::InvalidRpc);
        break;
      case bleloc::improv::RpcBuffer::Result::Complete: {
        Request r;
        r.command = s_rpc.command();
        r.len = uint8_t(s_rpc.data_len());
        std::memcpy(r.data, s_rpc.data(), r.len);
        if (xQueueSend(s_requests, &r, 0) != pdTRUE) set_error(Error::Unknown);
        break;
      }
    }
    return 0;
  }
  return BLE_ATT_ERR_UNLIKELY;
}

void build_services() {
  s_uuid_service = improv_uuid(0x00);
  s_uuid_state = improv_uuid(0x01);
  s_uuid_error = improv_uuid(0x02);
  s_uuid_rpc = improv_uuid(0x03);
  s_uuid_result = improv_uuid(0x04);
  s_uuid_caps = improv_uuid(0x05);

  std::memset(s_chrs, 0, sizeof(s_chrs));
  s_chrs[0] = {};
  s_chrs[0].uuid = &s_uuid_state.u;
  s_chrs[0].access_cb = access;
  s_chrs[0].arg = reinterpret_cast<void*>(uintptr_t(1));
  s_chrs[0].flags = BLE_GATT_CHR_F_READ | BLE_GATT_CHR_F_NOTIFY;
  s_chrs[0].val_handle = &s_state_handle;

  s_chrs[1].uuid = &s_uuid_error.u;
  s_chrs[1].access_cb = access;
  s_chrs[1].arg = reinterpret_cast<void*>(uintptr_t(2));
  s_chrs[1].flags = BLE_GATT_CHR_F_READ | BLE_GATT_CHR_F_NOTIFY;
  s_chrs[1].val_handle = &s_error_handle;

  s_chrs[2].uuid = &s_uuid_rpc.u;
  s_chrs[2].access_cb = access;
  s_chrs[2].arg = reinterpret_cast<void*>(uintptr_t(3));
  s_chrs[2].flags = BLE_GATT_CHR_F_WRITE;

  s_chrs[3].uuid = &s_uuid_result.u;
  s_chrs[3].access_cb = access;
  s_chrs[3].arg = reinterpret_cast<void*>(uintptr_t(4));
  s_chrs[3].flags = BLE_GATT_CHR_F_READ | BLE_GATT_CHR_F_NOTIFY;
  s_chrs[3].val_handle = &s_result_handle;

  s_chrs[4].uuid = &s_uuid_caps.u;
  s_chrs[4].access_cb = access;
  s_chrs[4].arg = reinterpret_cast<void*>(uintptr_t(5));
  s_chrs[4].flags = BLE_GATT_CHR_F_READ;
  // s_chrs[5] stays zero: terminator

  std::memset(s_svcs, 0, sizeof(s_svcs));
  s_svcs[0].type = BLE_GATT_SVC_TYPE_PRIMARY;
  s_svcs[0].uuid = &s_uuid_service.u;
  s_svcs[0].characteristics = s_chrs;
}

// ---------------------------------------------------------------- GAP

int gap_event(ble_gap_event* ev, void*) {
  switch (ev->type) {
    case BLE_GAP_EVENT_CONNECT:
      if (ev->connect.status == 0) {
        s_conn = ev->connect.conn_handle;
        ESP_LOGI(TAG, "client connected");
      } else {
        start_advertising();
      }
      break;
    case BLE_GAP_EVENT_DISCONNECT:
      s_conn = BLE_HS_CONN_HANDLE_NONE;
      s_rpc.reset();
      ESP_LOGI(TAG, "client disconnected");
      start_advertising();
      break;
    case BLE_GAP_EVENT_ADV_COMPLETE:
      start_advertising();
      break;
    default:
      break;
  }
  return 0;
}

void start_advertising() {
  ble_gap_adv_stop();
  // Flags, the Improv service UUID and manufacturer data 0xFFFF with the node id: 31 bytes.
  // The Improv service data (0x4677) is left out on purpose: the BLE-Loc
  // integration claims the node, not the generic "Improv via BLE" integration.
  uint8_t adv[31] = {0x02, 0x01, 0x06, 0x11, 0x07};
  const ble_uuid128_t svc = improv_uuid(0x00);
  std::memcpy(adv + 5, svc.value, 16);
  adv[21] = 0x09;  // length
  adv[22] = 0xFF;  // manufacturer specific data
  adv[23] = 0xFF;  // company id 0xFFFF, least significant byte first
  adv[24] = 0xFF;
  std::memcpy(adv + 25, s_node_id, 6);
  int rc = ble_gap_adv_set_data(adv, sizeof(adv));
  if (rc == 0) {
    uint8_t rsp[2 + sizeof(s_name)];
    const size_t n = std::strlen(s_name);
    rsp[0] = uint8_t(n + 1);
    rsp[1] = 0x09;  // complete local name
    std::memcpy(rsp + 2, s_name, n);
    rc = ble_gap_adv_rsp_set_data(rsp, n + 2);
  }
  if (rc != 0) {
    ESP_LOGE(TAG, "advertising data failed: %d", rc);
    return;
  }
  ble_gap_adv_params ap = {};
  ap.conn_mode = BLE_GAP_CONN_MODE_UND;
  ap.disc_mode = BLE_GAP_DISC_MODE_GEN;
  ap.itvl_min = 160;  // 100 ms
  ap.itvl_max = 240;
  rc = ble_gap_adv_start(s_own_addr_type, nullptr, BLE_HS_FOREVER, &ap, gap_event, nullptr);
  if (rc != 0 && rc != BLE_HS_EALREADY) ESP_LOGE(TAG, "advertising failed: %d", rc);
}

void on_sync() {
  int rc = ble_hs_util_ensure_addr(0);
  if (rc == 0) rc = ble_hs_id_infer_auto(0, &s_own_addr_type);
  if (rc != 0) ESP_LOGE(TAG, "no BLE address: %d", rc);
  start_advertising();
  ESP_LOGI(TAG, "Improv Wi-Fi via BLE ready as \"%s\"", s_name);
}

void on_reset(int reason) { ESP_LOGW(TAG, "BLE host reset, reason %d", reason); }

void host_task(void*) {
  nimble_port_run();
  nimble_port_freertos_deinit();
}

// ---------------------------------------------------------------- commands

void handle_wifi(const Request& r) {
  char ssid[33];
  char password[65];
  if (!bleloc::improv::parse_wifi_settings(r.data, r.len, ssid, sizeof(ssid), password, sizeof(password))) {
    set_error(Error::InvalidRpc);
    return;
  }
  set_error(Error::None);
  set_state(State::Provisioning);
  uint8_t reason = 0;
  if (!network::provision_wifi(ssid, password, kConnectTimeoutMs, &reason)) {
    ESP_LOGW(TAG, "cannot connect to \"%s\" (reason %u)", ssid, reason);
    set_error(Error::UnableToConnect);
    set_state(State::Authorized);
    return;
  }
  Provisioning p;
  config_store::load_provisioning(&p);
  copy_str(p.ssid, sizeof(p.ssid), ssid);
  copy_str(p.password, sizeof(p.password), password);
  if (config_store::save_provisioning(p) != ESP_OK) {
    set_error(Error::Unknown);
    set_state(State::Authorized);
    return;
  }
  webui::reload();
  ESP_LOGI(TAG, "WLAN \"%s\" stored; waiting for adoption by Home Assistant", ssid);
  set_state(State::Provisioned);
  // The redirect URL tells the BLE-Loc integration where to send the node key.
  uint8_t ip[4] = {};
  network::ipv4(ip);
  char url[40];
  std::snprintf(url, sizeof(url), "http://%u.%u.%u.%u/", ip[0], ip[1], ip[2], ip[3]);
  const char* strings[] = {url};
  send_result(bleloc::improv::kWifiSettings, strings, 1);
}

void handle_device_info() {
  const char* strings[] = {"BLE-Loc", esp_app_get_description()->version, BLELOC_BOARD, s_name};
  send_result(bleloc::improv::kDeviceInfo, strings, 4);
}

void handle_scan() {
  static network::ScanResult results[16];
  const int n = network::scan(results, 16);
  for (int i = 0; i < n; ++i) {
    char rssi[8];
    std::snprintf(rssi, sizeof(rssi), "%d", results[i].rssi);
    const char* strings[] = {results[i].ssid, rssi, results[i].secured ? "YES" : "NO"};
    send_result(bleloc::improv::kScanNetworks, strings, 3);
    vTaskDelay(pdMS_TO_TICKS(30));
  }
  send_result(bleloc::improv::kScanNetworks, nullptr, 0);
}

void worker(void*) {
  Request r;
  for (;;) {
    if (xQueueReceive(s_requests, &r, portMAX_DELAY) != pdTRUE) continue;
    ESP_LOGI(TAG, "command %u", r.command);
    switch (r.command) {
      case bleloc::improv::kWifiSettings:
        if (s_state == State::Provisioning) break;
        handle_wifi(r);
        break;
      case bleloc::improv::kIdentify:
        led::identify(5);
        send_result(bleloc::improv::kIdentify, nullptr, 0);
        break;
      case bleloc::improv::kDeviceInfo:
        handle_device_info();
        break;
      case bleloc::improv::kScanNetworks:
        handle_scan();
        break;
      default:
        set_error(Error::UnknownRpc);
        break;
    }
  }
}

}  // namespace

void start(const uint8_t node_id[6]) {
  std::memcpy(s_node_id, node_id, 6);
  std::snprintf(s_name, sizeof(s_name), "BLE-Loc-%02X%02X%02X", node_id[3], node_id[4], node_id[5]);
  s_caps = led::available() ? bleloc::improv::kCapabilityIdentify : 0;
  s_requests = xQueueCreate(2, sizeof(Request));
  xTaskCreate(worker, "improv", 4096, nullptr, 4, nullptr);

  if (nimble_port_init() != ESP_OK) {
    ESP_LOGE(TAG, "nimble_port_init failed");
    return;
  }
  ble_hs_cfg.sync_cb = on_sync;
  ble_hs_cfg.reset_cb = on_reset;
  ble_svc_gap_init();
  ble_svc_gatt_init();
  ble_svc_gap_device_name_set(s_name);
  build_services();
  int rc = ble_gatts_count_cfg(s_svcs);
  if (rc == 0) rc = ble_gatts_add_svcs(s_svcs);
  if (rc != 0) {
    ESP_LOGE(TAG, "GATT service failed: %d", rc);
    return;
  }
  nimble_port_freertos_init(host_task);
}

}  // namespace improv_ble
