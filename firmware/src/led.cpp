// SPDX-License-Identifier: Apache-2.0
#include "led.h"

#include "app_config.h"
#include "driver/gpio.h"
#include "esp_log.h"
#include "esp_timer.h"

#if BLELOC_LED_TYPE == BLELOC_LED_WS2812
#include "led_strip.h"
#endif

static const char* TAG = "led";

namespace led {
namespace {

constexpr int kPin = BLELOC_LED_GPIO;
volatile Mode s_mode = Mode::Off;
volatile int64_t s_identify_until_us = 0;
volatile bool s_portal = false;
uint32_t s_tick = 0;
esp_timer_handle_t s_timer = nullptr;
bool s_ready = false;

// Colours for RGB LEDs. A plain LED only uses on/off.
struct Rgb {
  uint8_t r, g, b;
  bool operator==(const Rgb& o) const { return r == o.r && g == o.g && b == o.b; }
};
constexpr Rgb kBlack{0, 0, 0};
constexpr Rgb kIdentify{255, 255, 255};  // white, full brightness
constexpr Rgb kPortal{60, 30, 0};        // amber: setup hotspot open
constexpr Rgb kWaiting{0, 0, 60};        // blue: waiting for network or server
constexpr Rgb kReset{80, 0, 0};          // red: factory reset pending
constexpr Rgb kConnected{0, 20, 0};      // dim green: connected

#if BLELOC_LED_TYPE == BLELOC_LED_WS2812
led_strip_handle_t s_strip = nullptr;
Rgb s_shown{1, 1, 1};  // forces the first refresh

void show(Rgb c) {
  if (c == s_shown) return;
  s_shown = c;
  led_strip_set_pixel(s_strip, 0, c.r, c.g, c.b);
  led_strip_refresh(s_strip);
}

bool hw_init() {
  led_strip_config_t strip = {};
  strip.strip_gpio_num = kPin;
  strip.max_leds = 1;
  strip.led_model = LED_MODEL_WS2812;
  strip.color_component_format = LED_STRIP_COLOR_COMPONENT_FMT_GRB;
  led_strip_rmt_config_t rmt = {};
  rmt.clk_src = RMT_CLK_SRC_DEFAULT;
  rmt.resolution_hz = 10 * 1000 * 1000;
  const esp_err_t err = led_strip_new_rmt_device(&strip, &rmt, &s_strip);
  if (err != ESP_OK) {
    ESP_LOGE(TAG, "WS2812 on GPIO%d failed: %s", kPin, esp_err_to_name(err));
    return false;
  }
  show(kBlack);
  return true;
}
#elif BLELOC_LED_TYPE == BLELOC_LED_GPIO_TYPE
void show(Rgb c) {
  const bool on = !(c == kBlack);
  gpio_set_level(static_cast<gpio_num_t>(kPin), (on == bool(BLELOC_LED_ACTIVE_HIGH)) ? 1 : 0);
}

bool hw_init() {
  gpio_config_t io = {};
  io.pin_bit_mask = 1ULL << kPin;
  io.mode = GPIO_MODE_OUTPUT;
  if (gpio_config(&io) != ESP_OK) return false;
  show(kBlack);
  return true;
}
#else
void show(Rgb) {}
bool hw_init() { return false; }
#endif

void tick(void*) {
  ++s_tick;
  if (esp_timer_get_time() < s_identify_until_us) {
    show(s_tick % 2 ? kIdentify : kBlack);  // 5 Hz
    return;
  }
  if (s_portal && s_mode != Mode::FastBlink) {
    const uint32_t phase = s_tick % 15;  // double blink every 1.5 s
    show(phase == 0 || phase == 3 ? kPortal : kBlack);
    return;
  }
  switch (s_mode) {
    case Mode::Off: show(kBlack); break;
    case Mode::On: show(kConnected); break;
    case Mode::SlowBlink: show(s_tick % 10 == 0 ? kWaiting : kBlack); break;
    case Mode::FastBlink: show((s_tick / 2) % 2 ? kReset : kBlack); break;
  }
}

}  // namespace

bool available() { return s_ready; }

void init() {
  if (BLELOC_LED_TYPE == BLELOC_LED_NONE || kPin < 0) return;
  s_ready = hw_init();
  if (!s_ready) return;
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
