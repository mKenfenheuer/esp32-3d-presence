// SPDX-License-Identifier: Apache-2.0
#include "ble_scanner.h"

#include <atomic>
#include <cstring>

#include "app_config.h"
#include "device_id.h"
#include "enroll.h"
#include "esp_log.h"
#include "host/ble_hs.h"
#include "host/util/util.h"
#include "measurement.h"
#include "nimble/nimble_port.h"
#include "nimble/nimble_port_freertos.h"
#include "services/gap/ble_svc_gap.h"
#include "services/gatt/ble_svc_gatt.h"
#include "settings.h"
#include "tracker_sound.h"
#include "util.h"

extern "C" void ble_store_config_init(void);

static const char* TAG = "ble";

namespace ble {
namespace {

QueueHandle_t s_queue = nullptr;
std::atomic<bool> s_synced{false};
std::atomic<bool> s_beacon_suspended{false};
std::atomic<uint32_t> s_seen{0};
std::atomic<uint32_t> s_dropped{0};
uint8_t s_own_addr_type = BLE_OWN_ADDR_PUBLIC;
bool s_beacon_active = false;
std::atomic<bool> s_scan_paused{false};
bool s_scan_active_mode = false;  // active scanning (scan responses) while names are requested

void start_scan();

void handle_disc(const ble_gap_disc_desc& d) {
  s_seen.fetch_add(1, std::memory_order_relaxed);
  RawMeasurement m = {};
  bleloc::DeviceInfo info;
  bleloc::AdvInput in;
  bleloc::reverse_bytes(d.addr.val, in.addr, 6);
  in.random = d.addr.type == BLE_ADDR_RANDOM || d.addr.type == BLE_ADDR_RANDOM_ID;
  in.data = d.data;
  in.len = d.length_data;

  settings::lock();
  const Settings& s = settings::current();
  bool report = d.rssi >= s.min_rssi && d.rssi != 127;
  if (report) {
    bleloc::DeriveOptions opt;
    opt.irks = s.irks;
    opt.irk_count = s.irk_count;
    opt.report_unresolved_rpa = s.report_unresolved_rpa;
    report = bleloc::derive_device(in, opt, &info);
  }
  if (report) {
    for (size_t i = 0; i < s.ignore_count; ++i) {
      if (bleloc::has_prefix(info.id, s.ignore_prefixes[i])) {
        report = false;
        break;
      }
    }
  }
  const bool names = s.report_names;
  settings::unlock();
  if (!report) return;

  std::memcpy(m.id, info.id, sizeof(m.id));
  m.rssi = d.rssi;
  m.has_tx_power = info.has_tx_power;
  m.tx_power = info.tx_power;
  m.rx_ms = now_ms();
  m.address_type = in.random ? 1 : 0;
  // Trackers carry their address so the server can ask for TRACKER_SOUND.
  const bool tracker = info.tracker != bleloc::TrackerNetwork::None;
  m.include_address = info.findmy || tracker || names;
  std::memcpy(m.address, in.addr, 6);
  m.findmy = info.findmy;
  m.findmy_status = info.findmy_status;
  m.fragment_len = info.findmy_fragment_len;
  std::memcpy(m.fragment, info.findmy_fragment, sizeof(m.fragment));
  m.tracker = static_cast<uint8_t>(info.tracker);
  m.tracker_separated = info.tracker_separated;
  m.tracker_info = info.tracker_info;
  if (names) {
    std::memcpy(m.name, info.name, sizeof(m.name));
    m.connectable = d.event_type == BLE_HCI_ADV_RPT_EVTYPE_ADV_IND || d.event_type == BLE_HCI_ADV_RPT_EVTYPE_DIR_IND;
    m.company_id = info.company_id;
  }
  if (xQueueSend(s_queue, &m, 0) != pdTRUE) s_dropped.fetch_add(1, std::memory_order_relaxed);
}

int scan_event(ble_gap_event* ev, void*) {
  switch (ev->type) {
    case BLE_GAP_EVENT_DISC:
      handle_disc(ev->disc);
      break;
    case BLE_GAP_EVENT_DISC_COMPLETE:
      if (!s_scan_paused) start_scan();
      break;
    default:
      break;
  }
  return 0;
}

void start_scan() {
  if (s_scan_paused) return;
  settings::lock();
  const bool active = settings::current().report_names;
  settings::unlock();
  ble_gap_disc_params p = {};
  p.itvl = 0x60;    // 60 ms
  p.window = 0x60;  // window == interval: listen all the time
  // While the server collects names (device setup), ask for scan responses:
  // many devices only send their name there.
  p.passive = active ? 0 : 1;
  s_scan_active_mode = active;
  p.filter_duplicates = 0;
  p.limited = 0;
  p.filter_policy = BLE_HCI_SCAN_FILT_NO_WL;
  const int rc = ble_gap_disc(s_own_addr_type, BLE_HS_FOREVER, &p, scan_event, nullptr);
  if (rc != 0 && rc != BLE_HS_EALREADY) ESP_LOGE(TAG, "scan start failed: %d", rc);
}

int beacon_event(ble_gap_event*, void*) { return 0; }

void stop_beacon() {
  if (s_beacon_active) {
    ble_gap_adv_stop();
    s_beacon_active = false;
  }
}

void start_beacon() {
  stop_beacon();
  if (!s_synced || s_beacon_suspended) return;
  const Settings s = settings::snapshot();
  if (!s.beacon_enabled) return;

  // Flags + Apple manufacturer data with the iBeacon layout.
  uint8_t adv[30] = {0x02, 0x01, 0x06, 0x1A, 0xFF, 0x4C, 0x00, 0x02, 0x15};
  std::memcpy(adv + 9, s.beacon_uuid, 16);
  adv[25] = uint8_t(s.beacon_major >> 8);
  adv[26] = uint8_t(s.beacon_major);
  adv[27] = uint8_t(s.beacon_minor >> 8);
  adv[28] = uint8_t(s.beacon_minor);
  adv[29] = uint8_t(s.beacon_tx_ref_rssi);
  int rc = ble_gap_adv_set_data(adv, sizeof(adv));
  if (rc != 0) {
    ESP_LOGE(TAG, "beacon data failed: %d", rc);
    return;
  }
  ble_gap_adv_params ap = {};
  ap.conn_mode = BLE_GAP_CONN_MODE_NON;
  ap.disc_mode = BLE_GAP_DISC_MODE_GEN;
  ap.itvl_min = 160;  // 100 ms
  ap.itvl_max = 160;
  rc = ble_gap_adv_start(s_own_addr_type, nullptr, BLE_HS_FOREVER, &ap, beacon_event, nullptr);
  if (rc == 0) {
    s_beacon_active = true;
    ESP_LOGI(TAG, "beacon on, major %u minor %u", s.beacon_major, s.beacon_minor);
  } else {
    ESP_LOGE(TAG, "beacon start failed: %d", rc);
  }
}

void on_sync() {
  int rc = ble_hs_util_ensure_addr(0);
  if (rc == 0) rc = ble_hs_id_infer_auto(0, &s_own_addr_type);
  if (rc != 0) ESP_LOGE(TAG, "no BLE address: %d", rc);
  s_synced = true;
  ESP_LOGI(TAG, "BLE host synced, scanning");
  start_scan();
  start_beacon();
#if BLELOC_ENROLL_DEBUG
  enroll::start("BLE-Loc", 900, nullptr);
#endif
}

void on_reset(int reason) {
  s_synced = false;
  s_beacon_active = false;
  ESP_LOGW(TAG, "BLE host reset, reason %d", reason);
}

void host_task(void*) {
  nimble_port_run();
  nimble_port_freertos_deinit();
}

}  // namespace

esp_err_t start(QueueHandle_t queue) {
  s_queue = queue;
  esp_err_t err = nimble_port_init();
  if (err != ESP_OK) {
    ESP_LOGE(TAG, "nimble_port_init: %s", esp_err_to_name(err));
    return err;
  }
  ble_hs_cfg.sync_cb = on_sync;
  ble_hs_cfg.reset_cb = on_reset;
  ble_hs_cfg.store_status_cb = ble_store_util_status_rr;
  ble_svc_gap_init();
  ble_svc_gatt_init();
  enroll::init();
  tracker_sound::init();
  ble_store_config_init();
  nimble_port_freertos_init(host_task);
  return ESP_OK;
}

bool synced() { return s_synced; }
uint8_t own_addr_type() { return s_own_addr_type; }
void update_beacon() { start_beacon(); }

void update_scan() {
  if (!s_synced || s_scan_paused) return;
  settings::lock();
  const bool active = settings::current().report_names;
  settings::unlock();
  if (active == s_scan_active_mode) return;
  // DISC_COMPLETE does not fire for a cancelled scan, so restart it here.
  ble_gap_disc_cancel();
  start_scan();
}

void pause_scan(bool pause) {
  s_scan_paused = pause;
  if (!s_synced) return;
  if (pause) {
    ble_gap_disc_cancel();
  } else {
    start_scan();
  }
}

void suspend_beacon(bool suspend) {
  s_beacon_suspended = suspend;
  if (suspend) {
    stop_beacon();
  } else {
    start_beacon();
  }
}

uint32_t adverts_seen() { return s_seen.load(); }
uint32_t dropped() { return s_dropped.load(); }

}  // namespace ble
