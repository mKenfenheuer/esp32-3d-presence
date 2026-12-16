// SPDX-License-Identifier: Apache-2.0
// NimBLE host, passive scanning and the node's own calibration iBeacon.
#pragma once

#include <cstdint>

#include "freertos/FreeRTOS.h"
#include "freertos/queue.h"

namespace ble {

// Starts the NimBLE host. Every reported advertisement goes to queue as RawMeasurement.
esp_err_t start(QueueHandle_t queue);
bool synced();
uint8_t own_addr_type();

// Re-reads the beacon settings and restarts advertising.
void update_beacon();
// Enrollment takes over the advertising slot while active.
void suspend_beacon(bool suspend);
// Switches between passive and active scanning after a settings change.
void update_scan();
// Pairing as central needs the scanner stopped while it connects.
void pause_scan(bool pause);

uint32_t adverts_seen();
uint32_t dropped();

}  // namespace ble
