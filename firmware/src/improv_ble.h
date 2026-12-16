// SPDX-License-Identifier: Apache-2.0
// BLE setup for nodes without WLAN credentials, using the Improv Wi-Fi BLE
// protocol. The BLE-Loc Home Assistant integration finds the node via
// Bluetooth (adapter or proxy) by the Improv service UUID and the manufacturer
// data 0xFFFF + node id, sends the WLAN name and password, gets the node's IP
// address back and then adopts the node (see webui.h, POST /api/adopt).
#pragma once

#include <cstdint>

namespace improv_ble {

// Starts the NimBLE host with the Improv service. Only for nodes whose BLE
// scanner does not run (no node key yet).
void start(const uint8_t node_id[6]);

}  // namespace improv_ble
