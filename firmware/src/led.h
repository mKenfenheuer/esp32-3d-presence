// SPDX-License-Identifier: Apache-2.0
// Status LED. Boards without a plain LED (BLELOC_LED_GPIO = -1) ignore all calls.
#pragma once

#include <cstdint>

namespace led {

enum class Mode {
  Off,        // connected, LED disabled by config
  On,         // connected, LED enabled by config
  SlowBlink,  // waiting for network or server
  FastBlink,  // factory reset pending
};

void init();
void set_mode(Mode mode);
void identify(uint32_t seconds);
// The fallback hotspot is open: double blink, overrides the mode.
void set_portal(bool active);
bool available();

}  // namespace led
