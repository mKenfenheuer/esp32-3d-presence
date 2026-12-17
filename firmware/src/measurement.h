// SPDX-License-Identifier: Apache-2.0
// One received advertisement, passed from the BLE task to the transport task.
#pragma once

#include <cstdint>

#include "device_id.h"

struct RawMeasurement {
  char id[bleloc::kDeviceIdSize];
  int8_t rssi;
  int8_t tx_power;
  bool has_tx_power;
  uint32_t rx_ms;
  bool include_address;
  uint8_t address[6];  // MSB first
  uint8_t address_type;  // 0 public, 1 random
  bool findmy;
  uint8_t findmy_status;
  uint8_t fragment_len;
  uint8_t fragment[bleloc::kFindMyFragmentSize];
  char name[bleloc::kNameSize];
  bool connectable;     // only filled while names are requested
  uint16_t company_id;  // same
  uint8_t tracker;      // bleloc::TrackerNetwork, always filled
  bool tracker_separated;
  uint8_t tracker_info;
};
