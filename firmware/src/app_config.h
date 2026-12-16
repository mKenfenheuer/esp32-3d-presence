// SPDX-License-Identifier: Apache-2.0
// Board-specific settings. platformio.ini sets them per environment.
#pragma once

#include <cstdint>

#ifndef BLELOC_BOARD
#define BLELOC_BOARD "esp32"
#endif
#ifndef BLELOC_LED_GPIO
#define BLELOC_LED_GPIO -1
#endif
#ifndef BLELOC_LED_ACTIVE_HIGH
#define BLELOC_LED_ACTIVE_HIGH 1
#endif
// Status LED type: none, a plain LED on a GPIO, or one WS2812 RGB LED.
#define BLELOC_LED_NONE 0
#define BLELOC_LED_GPIO_TYPE 1
#define BLELOC_LED_WS2812 2
#ifndef BLELOC_LED_TYPE
#if BLELOC_LED_GPIO >= 0
#define BLELOC_LED_TYPE BLELOC_LED_GPIO_TYPE
#else
#define BLELOC_LED_TYPE BLELOC_LED_NONE
#endif
#endif
#ifndef BLELOC_BUTTON_GPIO
#define BLELOC_BUTTON_GPIO -1
#endif
#ifndef BLELOC_MAX_DEVICES
#define BLELOC_MAX_DEVICES 100
#endif
// Debug only: opens enrollment right after the BLE host starts (never in releases).
#ifndef BLELOC_ENROLL_DEBUG
#define BLELOC_ENROLL_DEBUG 0
#endif

#ifndef BLELOC_WEBUI_SELFTEST
#define BLELOC_WEBUI_SELFTEST 0
#endif
#ifndef BLELOC_ETHERNET
#define BLELOC_ETHERNET 0
#endif

namespace app {
constexpr int kMeasurementQueueDepth = 48;
constexpr uint32_t kFactoryResetHoldMs = 5000;
// Without uplink for this long, the node opens its fallback hotspot.
constexpr uint32_t kApFallbackMs = 60 * 1000;
// Once the uplink is back, the hotspot closes after this long without clients.
constexpr uint32_t kApIdleCloseMs = 60 * 1000;
// Web UI login sessions expire after this long without a request.
constexpr uint32_t kWebSessionIdleMs = 30 * 60 * 1000;
}  // namespace app
