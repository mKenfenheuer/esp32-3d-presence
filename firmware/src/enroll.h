// SPDX-License-Identifier: Apache-2.0
// Enrollment: the node advertises as a connectable BLE HID device. A phone that
// pairs with it hands over its Identity Resolving Key (IRK) during bonding.
#pragma once

#include <cstdint>

#include "esp_err.h"

namespace enroll {

// Called from the NimBLE host task. irk and address are MSB first.
using Callback = void (*)(const uint8_t irk[16], const uint8_t address[6]);

// Registers the GATT services and security settings. Call before the host starts.
void init();
esp_err_t start(const char* name, uint32_t timeout_s, Callback cb);
void stop();
bool active();

}  // namespace enroll
