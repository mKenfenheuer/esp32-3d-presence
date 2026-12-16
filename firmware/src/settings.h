// SPDX-License-Identifier: Apache-2.0
// Runtime settings derived from the last Config received from the server.
#pragma once

#include <cstddef>
#include <cstdint>

#include "bleloc.pb.h"
#include "device_id.h"

struct Settings {
  static constexpr size_t kMaxIrks = sizeof(bleloc_v1_Config::irks) / sizeof(bleloc_v1_KnownIrk);
  static constexpr size_t kMaxIgnore = sizeof(bleloc_v1_Config::ignore_prefixes) /
                                       sizeof(bleloc_v1_Config::ignore_prefixes[0]);

  char name[33] = {0};
  int min_rssi = -100;
  uint32_t flush_interval_ms = 50;
  uint32_t heartbeat_interval_s = 10;
  bool report_unresolved_rpa = false;
  bool report_names = false;
  bleloc::IrkEntry irks[kMaxIrks] = {};
  size_t irk_count = 0;
  bool beacon_enabled = false;
  uint8_t beacon_uuid[16] = {0};
  uint16_t beacon_major = 0;
  uint16_t beacon_minor = 0;
  int8_t beacon_tx_ref_rssi = -59;
  uint32_t forget_ms = 150000;
  char ignore_prefixes[kMaxIgnore][17] = {};
  size_t ignore_count = 0;
  bool led_enabled = false;
  uint32_t config_hash = 0;  // 0: no config received yet
};

namespace settings {

// Loads the stored Config from NVS, or defaults.
void init();
// Applies a Config. Persists the payload if persist is set and the hash changed.
void apply(const bleloc_v1_Config& cfg, const uint8_t* payload, size_t len, bool persist);

// Access to the current settings; hold the lock while reading.
void lock();
void unlock();
const Settings& current();
Settings snapshot();

}  // namespace settings
