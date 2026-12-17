// SPDX-License-Identifier: Apache-2.0
// BLE-Loc node: scans BLE advertisements and forwards raw RSSI values to the
// BLE-Loc server via signed UDP (docs/protocol.md).
#include "app_config.h"
#include "ble_scanner.h"
#include "config_store.h"
#include "driver/gpio.h"
#include "esp_app_desc.h"
#include "esp_event.h"
#include "esp_log.h"
#include "esp_mac.h"
#include "esp_netif.h"
#include "esp_system.h"
#include "freertos/FreeRTOS.h"
#include "freertos/queue.h"
#include "freertos/task.h"
#include "improv_ble.h"
#include "led.h"
#include "measurement.h"
#include "network.h"
#include "ota.h"
#include "settings.h"
#include "transport.h"
#include "webui.h"
#include "util.h"

static const char* TAG = "main";

#if BLELOC_WEBUI_SELFTEST
namespace webui_selftest {
void start();
}
#endif

namespace {

bool button_pressed() {
  if (BLELOC_BUTTON_GPIO < 0) return false;
  return gpio_get_level(static_cast<gpio_num_t>(BLELOC_BUTTON_GPIO)) == 0;  // active low
}

// Holding the button for 5 s during boot erases provisioning and config.
void check_factory_reset() {
  if (BLELOC_BUTTON_GPIO < 0) return;
  const gpio_num_t pin = static_cast<gpio_num_t>(BLELOC_BUTTON_GPIO);
  gpio_config_t io = {};
  io.pin_bit_mask = 1ULL << (BLELOC_BUTTON_GPIO < 0 ? 0 : BLELOC_BUTTON_GPIO);
  io.mode = GPIO_MODE_INPUT;
  // Input-only pins (e.g. GPIO34 on the ESP32-POE) have an external pull-up.
  io.pull_up_en = GPIO_IS_VALID_OUTPUT_GPIO(pin) ? GPIO_PULLUP_ENABLE : GPIO_PULLUP_DISABLE;
  gpio_config(&io);
  vTaskDelay(pdMS_TO_TICKS(20));
  if (!button_pressed()) return;

  ESP_LOGW(TAG, "button held: keep it pressed for 5 s to reset the node");
  led::set_mode(led::Mode::FastBlink);
  const uint32_t start = now_ms();
  while (button_pressed()) {
    if (now_ms() - start >= app::kFactoryResetHoldMs) {
      config_store::factory_reset();
      ESP_LOGW(TAG, "factory reset done");
      led::set_mode(led::Mode::On);
      while (button_pressed()) vTaskDelay(pdMS_TO_TICKS(50));
      esp_restart();
    }
    vTaskDelay(pdMS_TO_TICKS(50));
  }
  led::set_mode(led::Mode::Off);
}

}  // namespace

extern "C" void app_main(void) {
  ESP_ERROR_CHECK(config_store::init());
  ESP_ERROR_CHECK(esp_netif_init());
  ESP_ERROR_CHECK(esp_event_loop_create_default());
  led::init();

  uint8_t node_id[6];
  ESP_ERROR_CHECK(esp_read_mac(node_id, ESP_MAC_BASE));
  ESP_LOGI(TAG, "BLE-Loc node %s on %s, id %02x%02x%02x%02x%02x%02x", esp_app_get_description()->version,
           BLELOC_BOARD, node_id[0], node_id[1], node_id[2], node_id[3], node_id[4], node_id[5]);

  check_factory_reset();

  Provisioning prov;
  config_store::load_provisioning(&prov);
  const uint32_t boot_count = config_store::next_boot_count();
  settings::init();

  // Network and web UI run in every state; the fallback hotspot opens by itself
  // while the node is unconfigured or offline.
  ESP_ERROR_CHECK(network::start(prov, node_id));
  webui::start(prov, node_id);
#if BLELOC_WEBUI_SELFTEST
  webui_selftest::start();
#endif

  if (!prov.complete()) {
    ESP_LOGW(TAG, "not provisioned: set it up at http://%s.local/ or via the hotspot", network::hostname());
    // Nothing can confirm this image without a server, and a reboot after setup
    // must not roll back to whatever firmware was on the node before.
    ota::mark_valid();
    // Without WLAN credentials, the Home Assistant Companion app can send them via Improv.
    if (!BLELOC_ETHERNET && !prov.has_wifi()) improv_ble::start(node_id);
    return;
  }

  QueueHandle_t queue = xQueueCreate(app::kMeasurementQueueDepth, sizeof(RawMeasurement));
  ESP_ERROR_CHECK(ble::start(queue));
  transport::start(prov, node_id, boot_count, queue);
}
