// SPDX-License-Identifier: Apache-2.0
// Network uplink: WLAN station with automatic reconnect, or Ethernet on PoE boards.
// A fallback hotspot "BLE-Loc-XXXXXX" opens while the node has no uplink
// configuration or has been offline for app::kApFallbackMs. It closes again
// once the uplink is back and no client has used the hotspot for a while.
#pragma once

#include <cstddef>
#include <cstdint>

#include "config_store.h"
#include "freertos/FreeRTOS.h"

namespace network {

esp_err_t start(const Provisioning& prov, const uint8_t node_id[6]);
bool is_up();
bool wait_up(TickType_t timeout);
// True once the uplink had an IP address since boot.
bool was_ever_up();
bool ipv4(uint8_t out[4]);
// WLAN signal strength in dBm, 0 for Ethernet or when disconnected.
int8_t rssi();
const char* hostname();

struct Status {
  bool ethernet = false;
  bool up = false;
  bool configured = false;     // has WLAN credentials (or Ethernet)
  char ssid[33] = {0};
  int8_t rssi = 0;
  uint8_t channel = 0;
  uint8_t ip[4] = {0};
  uint8_t last_disconnect_reason = 0;
  uint32_t up_for_ms = 0;
  bool ap_active = false;
  bool ap_secured = false;
  uint8_t ap_clients = 0;
  char ap_ssid[33] = {0};
};
Status status();

struct ScanResult {
  char ssid[33];
  int8_t rssi;
  uint8_t channel;
  bool secured;
};
// Blocking WLAN scan (about 2 s), strongest first, one entry per SSID.
// Returns the number of results or -1 if the radio is busy.
int scan(ScanResult* out, size_t cap);

// Applies WLAN credentials at runtime (Improv) and waits for an IP address.
// On failure the station is unconfigured again. Does not persist anything.
// last_reason receives the disconnect reason of the failed attempt.
bool provision_wifi(const char* ssid, const char* password, uint32_t timeout_ms, uint8_t* last_reason);

// True if the request arrived on the hotspot interface (captive portal redirect).
bool is_ap_address(uint32_t local_ipv4_network_order);

}  // namespace network
