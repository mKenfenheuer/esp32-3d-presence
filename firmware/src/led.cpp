// SPDX-License-Identifier: Apache-2.0
#include "led.h"

#include "app_config.h"
#include "driver/gpio.h"
#include "esp_timer.h"

namespace led {
namespace {

constexpr int kPin = BLELOC_LED_GPIO;
volatile Mode s_mode = Mode::Off;
volatile int64_t s_identify_until_us = 0;
volatile bool s_portal = false;
uint32_t s_tick = 0;
esp_timer_handle_t s_timer = nullptr;

void write(bool on) {
  if (kPin < 0) return;
  gpio_set_level(static_cast<gpio_num_t>(kPin), (on == bool(BLELOC_LED_ACTIVE_HIGH)) ? 1 : 0);
}

void tick(void*) {
  ++s_tick;
  if (esp_timer_get_time() < s_identify_until_us) {
    write(s_tick % 2);  // 5 Hz
    return;
  }
  if (s_portal && s_mode != Mode::FastBlink) {
    const uint32_t phase = s_tick % 15;  // double blink every 1.5 s
    write(phase == 0 || phase == 3);
    return;
  }
  switch (s_mode) {
    case Mode::Off: write(false); break;
    case Mode::On: write(true); break;
    case Mode::SlowBlink: write(s_tick % 10 == 0); break;
    case Mode::FastBlink: write((s_tick / 2) % 2); break;
  }
}

}  // namespace

bool available() { return kPin >= 0; }

void init() {
  if (kPin < 0) return;
  gpio_config_t io = {};
  io.pin_bit_mask = 1ULL << (kPin < 0 ? 0 : kPin);
  io.mode = GPIO_MODE_OUTPUT;
  gpio_config(&io);
  write(false);
  esp_timer_create_args_t args = {};
  args.callback = tick;
  args.name = "led";
  esp_timer_create(&args, &s_timer);
  esp_timer_start_periodic(s_timer, 100 * 1000);
}

void set_mode(Mode mode) { s_mode = mode; }

void set_portal(bool active) { s_portal = active; }

void identify(uint32_t seconds) {
  s_identify_until_us = esp_timer_get_time() + int64_t(seconds) * 1000000;
}

}  // namespace led
