// SPDX-License-Identifier: Apache-2.0
// Enrollment: the node advertises as a connectable BLE HID device. A phone that
// pairs with it hands over its Identity Resolving Key (IRK) during bonding.
#pragma once

#include <cstdint>

#include "esp_err.h"

namespace enroll {

// Called from the NimBLE host task. irk and address are MSB first; irk is
// nullptr if the peer bonded without one (it uses a fixed address).
using Callback = void (*)(const uint8_t irk[16], const uint8_t address[6]);
/// Called once when a pairing as central fails before a key arrived, e.g. "connect 13".
using FailCallback = void (*)(const char* error);

// Registers the GATT services and security settings. Call before the host starts.
void init();
esp_err_t start(const char* name, uint32_t timeout_s, Callback cb);
// Connects to a device as central and starts pairing; the device asks its
// user to confirm. address is MSB first, address_type 0 public, 1 random.
esp_err_t pair(const uint8_t address[6], uint8_t address_type, uint32_t timeout_s, Callback cb, FailCallback fail = nullptr);
void stop();
bool active();

}  // namespace enroll
