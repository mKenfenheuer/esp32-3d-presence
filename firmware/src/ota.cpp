// SPDX-License-Identifier: Apache-2.0
#include "ota.h"

#include <atomic>
#include <cstdarg>
#include <cstdio>
#include <cstring>

#include "bleloc_crypto.h"
#include "esp_crt_bundle.h"
#include "esp_http_client.h"
#include "esp_https_ota.h"
#include "esp_log.h"
#include "esp_ota_ops.h"
#include "esp_partition.h"
#include "esp_system.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "hex.h"
#include "mbedtls/sha256.h"
#include "util.h"

static const char* TAG = "ota";

namespace ota {
namespace {

std::atomic<bool> s_running{false};
char s_url[201];
char s_status[64];
portMUX_TYPE s_status_lock = portMUX_INITIALIZER_UNLOCKED;

void set_status(const char* fmt, ...) {
  char tmp[sizeof(s_status)];
  va_list args;
  va_start(args, fmt);
  vsnprintf(tmp, sizeof(tmp), fmt, args);
  va_end(args);
  portENTER_CRITICAL(&s_status_lock);
  std::memcpy(s_status, tmp, sizeof(s_status));
  portEXIT_CRITICAL(&s_status_lock);
}
uint8_t s_expected[32];

bool image_hash(const esp_partition_t* part, size_t len, uint8_t out[32]) {
  mbedtls_sha256_context ctx;
  mbedtls_sha256_init(&ctx);
  mbedtls_sha256_starts(&ctx, 0);
  static uint8_t buf[4096];
  bool ok = true;
  for (size_t off = 0; off < len; off += sizeof(buf)) {
    const size_t n = (len - off) < sizeof(buf) ? (len - off) : sizeof(buf);
    if (esp_partition_read(part, off, buf, n) != ESP_OK) {
      ok = false;
      break;
    }
    mbedtls_sha256_update(&ctx, buf, n);
  }
  mbedtls_sha256_finish(&ctx, out);
  mbedtls_sha256_free(&ctx);
  return ok;
}

void ota_task(void*) {
  ESP_LOGI(TAG, "downloading %s", s_url);
  esp_http_client_config_t http = {};
  http.url = s_url;
  http.timeout_ms = 15000;
  http.keep_alive_enable = true;
  if (std::strncmp(s_url, "https://", 8) == 0) http.crt_bundle_attach = esp_crt_bundle_attach;
  esp_https_ota_config_t cfg = {};
  cfg.http_config = &http;

  esp_https_ota_handle_t handle = nullptr;
  set_status("downloading");
  esp_err_t err = esp_https_ota_begin(&cfg, &handle);
  if (err == ESP_OK) {
    const int total = esp_https_ota_get_image_size(handle);
    int last_pct = -1;
    while ((err = esp_https_ota_perform(handle)) == ESP_ERR_HTTPS_OTA_IN_PROGRESS) {
      const int read = esp_https_ota_get_image_len_read(handle);
      const int pct = total > 0 ? read * 100 / total : -1;
      if (pct != last_pct && pct >= 0) {
        last_pct = pct;
        set_status("downloading %d%%", pct);
      }
    }
  } else {
    set_status("connect failed: %s", esp_err_to_name(err));
  }
  if (err == ESP_OK && esp_https_ota_is_complete_data_received(handle)) {
    const int len = esp_https_ota_get_image_len_read(handle);
    const esp_partition_t* part = esp_ota_get_next_update_partition(nullptr);
    uint8_t digest[32];
    if (len > 0 && part && image_hash(part, size_t(len), digest) &&
        bleloc::equal_ct(digest, s_expected, sizeof(digest))) {
      err = esp_https_ota_finish(handle);  // validates the image and sets the boot partition
      handle = nullptr;
      if (err == ESP_OK) {
        ESP_LOGI(TAG, "update of %d bytes verified, restarting", len);
        vTaskDelay(pdMS_TO_TICKS(500));
        esp_restart();
      }
      ESP_LOGE(TAG, "image rejected: %s", esp_err_to_name(err));
      set_status("image rejected: %s", esp_err_to_name(err));
    } else {
      char hex[65];
      bleloc::to_hex(digest, 32, hex);
      ESP_LOGE(TAG, "SHA-256 mismatch (got %s), update discarded", hex);
      set_status("sha256 mismatch after %d bytes", len);
    }
  } else {
    ESP_LOGE(TAG, "download failed: %s", esp_err_to_name(err));
    if (handle) {
      set_status("download failed after %d bytes: %s", esp_https_ota_get_image_len_read(handle), esp_err_to_name(err));
    } else if (std::strncmp(s_status, "connect", 7) != 0) {
      set_status("download failed: %s", esp_err_to_name(err));
    }
  }
  if (handle) esp_https_ota_abort(handle);
  s_running = false;
  vTaskDelete(nullptr);
}

}  // namespace

StartResult start(const char* url, const uint8_t sha256[32]) {
  if (!url || !url[0] || std::strlen(url) >= sizeof(s_url)) return StartResult::Invalid;
  if (std::strncmp(url, "http://", 7) != 0 && std::strncmp(url, "https://", 8) != 0) return StartResult::Invalid;
  bool expected = false;
  if (!s_running.compare_exchange_strong(expected, true)) return StartResult::Busy;
  copy_str(s_url, sizeof(s_url), url);
  std::memcpy(s_expected, sha256, 32);
  if (xTaskCreate(ota_task, "ota", 8192, nullptr, 4, nullptr) != pdPASS) {
    s_running = false;
    return StartResult::Busy;
  }
  return StartResult::Started;
}

bool running() { return s_running; }

const char* status() {
  static char copy[sizeof(s_status)];
  static bool checked_rollback = false;
  if (!checked_rollback) {
    checked_rollback = true;
    // A previous update that did not start leaves its partition marked invalid.
    const esp_partition_t* bad = esp_ota_get_last_invalid_partition();
    esp_app_desc_t desc;
    if (s_status[0] == 0 && bad && esp_ota_get_partition_description(bad, &desc) == ESP_OK) {
      set_status("rolled back from %s", desc.version);
    }
  }
  portENTER_CRITICAL(&s_status_lock);
  std::memcpy(copy, s_status, sizeof(copy));
  portEXIT_CRITICAL(&s_status_lock);
  return copy;
}

bool pending_verify() {
  esp_ota_img_states_t state;
  const esp_partition_t* run = esp_ota_get_running_partition();
  return esp_ota_get_state_partition(run, &state) == ESP_OK && state == ESP_OTA_IMG_PENDING_VERIFY;
}

void mark_valid() {
  if (pending_verify()) {
    esp_ota_mark_app_valid_cancel_rollback();
    ESP_LOGI(TAG, "new firmware confirmed");
  }
}

void rollback() {
  ESP_LOGE(TAG, "no server session with the new firmware, rolling back");
  esp_ota_mark_app_invalid_rollback_and_reboot();
  esp_restart();
}

}  // namespace ota
