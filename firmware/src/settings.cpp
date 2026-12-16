// SPDX-License-Identifier: Apache-2.0
#include "settings.h"

#include <cstring>

#include "config_store.h"
#include "esp_log.h"
#include "frame.h"
#include "freertos/FreeRTOS.h"
#include "freertos/semphr.h"
#include "pb_decode.h"
#include "util.h"

static const char* TAG = "settings";

namespace settings {
namespace {

SemaphoreHandle_t s_lock = nullptr;
Settings s_current;
bleloc_v1_Config s_decoded;  // large, keep off the stack
uint8_t s_payload[bleloc::kMaxPayloadSize];

template <typename T>
T clamp(T v, T lo, T hi) {
  return v < lo ? lo : (v > hi ? hi : v);
}

Settings from_config(const bleloc_v1_Config& c, uint32_t hash) {
  Settings s;
  copy_str(s.name, sizeof(s.name), c.name);
  s.min_rssi = c.min_rssi != 0 ? clamp<int>(c.min_rssi, -127, 0) : -100;
  s.flush_interval_ms = c.flush_interval_ms != 0 ? clamp<uint32_t>(c.flush_interval_ms, 10, 1000) : 50;
  s.heartbeat_interval_s = c.heartbeat_interval_s != 0 ? clamp<uint32_t>(c.heartbeat_interval_s, 2, 300) : 10;
  s.report_unresolved_rpa = c.report_unresolved_rpa;
  s.report_names = c.report_names;
  for (pb_size_t i = 0; i < c.irks_count && s.irk_count < Settings::kMaxIrks; ++i) {
    if (c.irks[i].irk.size != 16 || c.irks[i].id[0] == 0) continue;
    bleloc::IrkEntry& e = s.irks[s.irk_count++];
    copy_str(e.id, sizeof(e.id), c.irks[i].id);
    std::memcpy(e.irk, c.irks[i].irk.bytes, 16);
  }
  s.beacon_enabled = c.beacon_enabled && c.beacon_uuid.size == 16;
  if (s.beacon_enabled) std::memcpy(s.beacon_uuid, c.beacon_uuid.bytes, 16);
  s.beacon_major = static_cast<uint16_t>(c.beacon_major);
  s.beacon_minor = static_cast<uint16_t>(c.beacon_minor);
  s.beacon_tx_ref_rssi = c.beacon_tx_ref_rssi != 0 ? static_cast<int8_t>(clamp<int>(c.beacon_tx_ref_rssi, -127, 0)) : -59;
  s.forget_ms = c.forget_ms != 0 ? c.forget_ms : 150000;
  for (pb_size_t i = 0; i < c.ignore_prefixes_count && s.ignore_count < Settings::kMaxIgnore; ++i) {
    if (c.ignore_prefixes[i][0] == 0) continue;
    copy_str(s.ignore_prefixes[s.ignore_count++], sizeof(s.ignore_prefixes[0]), c.ignore_prefixes[i]);
  }
  s.led_enabled = c.led_enabled;
  s.config_hash = hash;
  return s;
}

}  // namespace

void init() {
  s_lock = xSemaphoreCreateMutex();
  const size_t len = config_store::load_config_payload(s_payload, sizeof(s_payload));
  if (len == 0) {
    ESP_LOGI(TAG, "no stored config, using defaults");
    return;
  }
  s_decoded = bleloc_v1_Config_init_zero;
  pb_istream_t is = pb_istream_from_buffer(s_payload, len);
  if (!pb_decode(&is, bleloc_v1_Config_fields, &s_decoded)) {
    ESP_LOGW(TAG, "stored config invalid: %s", PB_GET_ERROR(&is));
    return;
  }
  apply(s_decoded, s_payload, len, false);
}

void apply(const bleloc_v1_Config& cfg, const uint8_t* payload, size_t len, bool persist) {
  const uint32_t hash = bleloc::config_hash(payload, len);
  Settings next = from_config(cfg, hash);
  lock();
  const bool changed = s_current.config_hash != hash;
  s_current = next;
  unlock();
  if (persist && changed) {
    if (config_store::save_config_payload(payload, len) != ESP_OK) ESP_LOGE(TAG, "cannot persist config");
  }
  ESP_LOGI(TAG, "config %08lx applied: %u IRKs, beacon %s, flush %lu ms", static_cast<unsigned long>(hash),
           static_cast<unsigned>(next.irk_count), next.beacon_enabled ? "on" : "off",
           static_cast<unsigned long>(next.flush_interval_ms));
}

void lock() { xSemaphoreTake(s_lock, portMAX_DELAY); }
void unlock() { xSemaphoreGive(s_lock); }
const Settings& current() { return s_current; }

Settings snapshot() {
  lock();
  Settings copy = s_current;
  unlock();
  return copy;
}

}  // namespace settings
