// SPDX-License-Identifier: Apache-2.0
#include "config_store.h"

#include <cstring>

#include "app_config.h"
#include "bleloc_crypto.h"
#include "esp_log.h"
#include "esp_random.h"
#include "nvs.h"
#include "nvs_flash.h"

static const char* TAG = "store";
static const char* kNamespace = "bleloc";

namespace {

constexpr uint32_t kPbkdf2Iterations = 2048;

// Layout of the first firmware versions, migrated on load.
struct ProvisioningV1 {
  uint8_t version;
  char ssid[33];
  char password[65];
  char server_host[64];
  uint16_t server_port;
  bool has_key;
  uint8_t key[bleloc::kKeySize];
  char name[33];
};

void hash_password(const char* password, const uint8_t* salt, uint8_t out[32]) {
  bleloc::pbkdf2_sha256(reinterpret_cast<const uint8_t*>(password), std::strlen(password), salt,
                        Provisioning::kSaltSize, kPbkdf2Iterations, out);
}

}  // namespace

bool Provisioning::has_wifi() const { return !BLELOC_ETHERNET && ssid[0] != 0; }

bool Provisioning::complete() const {
  if (!has_key) return false;
  return BLELOC_ETHERNET || ssid[0] != 0;
}

void Provisioning::set_admin_password(const char* password) {
  if (!password || !password[0]) {
    has_admin = false;
    std::memset(admin_salt, 0, sizeof(admin_salt));
    std::memset(admin_hash, 0, sizeof(admin_hash));
    return;
  }
  esp_fill_random(admin_salt, sizeof(admin_salt));
  hash_password(password, admin_salt, admin_hash);
  has_admin = true;
}

bool Provisioning::check_admin_password(const char* password) const {
  if (!has_admin) return true;
  uint8_t h[32];
  hash_password(password, admin_salt, h);
  return bleloc::equal_ct(h, admin_hash, sizeof(h));
}

namespace config_store {
namespace {

class Handle {
 public:
  explicit Handle(nvs_open_mode_t mode) { err_ = nvs_open(kNamespace, mode, &h_); }
  ~Handle() {
    if (err_ == ESP_OK) nvs_close(h_);
  }
  bool ok() const { return err_ == ESP_OK; }
  nvs_handle_t get() const { return h_; }

 private:
  nvs_handle_t h_ = 0;
  esp_err_t err_;
};

}  // namespace

esp_err_t init() {
  esp_err_t err = nvs_flash_init();
  if (err == ESP_ERR_NVS_NO_FREE_PAGES || err == ESP_ERR_NVS_NEW_VERSION_FOUND) {
    ESP_LOGW(TAG, "NVS erased (%s)", esp_err_to_name(err));
    ESP_ERROR_CHECK(nvs_flash_erase());
    err = nvs_flash_init();
  }
  return err;
}

bool load_provisioning(Provisioning* out) {
  Handle h(NVS_READONLY);
  if (!h.ok()) return false;
  Provisioning p;
  size_t len = 0;
  if (nvs_get_blob(h.get(), "prov", nullptr, &len) != ESP_OK) return false;
  if (len == sizeof(ProvisioningV1)) {
    ProvisioningV1 old;
    if (nvs_get_blob(h.get(), "prov", &old, &len) != ESP_OK || old.version != 1) return false;
    std::memcpy(p.ssid, old.ssid, sizeof(p.ssid));
    std::memcpy(p.password, old.password, sizeof(p.password));
    std::memcpy(p.server_host, old.server_host, sizeof(p.server_host));
    p.server_port = old.server_port;
    p.has_key = old.has_key;
    std::memcpy(p.key, old.key, sizeof(p.key));
    std::memcpy(p.name, old.name, sizeof(p.name));
    ESP_LOGI(TAG, "migrated provisioning v1");
  } else if (len != sizeof(p) || nvs_get_blob(h.get(), "prov", &p, &len) != ESP_OK ||
             p.version != Provisioning::kVersion) {
    return false;
  }
  p.ssid[sizeof(p.ssid) - 1] = 0;
  p.password[sizeof(p.password) - 1] = 0;
  p.server_host[sizeof(p.server_host) - 1] = 0;
  p.name[sizeof(p.name) - 1] = 0;
  p.ap_password[sizeof(p.ap_password) - 1] = 0;
  *out = p;
  return true;
}

esp_err_t save_provisioning(const Provisioning& in) {
  Handle h(NVS_READWRITE);
  if (!h.ok()) return ESP_FAIL;
  Provisioning p = in;
  p.version = Provisioning::kVersion;
  esp_err_t err = nvs_set_blob(h.get(), "prov", &p, sizeof(p));
  if (err == ESP_OK) err = nvs_commit(h.get());
  return err;
}

uint32_t next_boot_count() {
  Handle h(NVS_READWRITE);
  uint32_t count = 0;
  if (!h.ok()) return 1;
  nvs_get_u32(h.get(), "boot", &count);
  ++count;
  if (nvs_set_u32(h.get(), "boot", count) != ESP_OK || nvs_commit(h.get()) != ESP_OK)
    ESP_LOGE(TAG, "cannot persist boot counter");
  return count;
}

size_t load_config_payload(uint8_t* buf, size_t cap) {
  Handle h(NVS_READONLY);
  if (!h.ok()) return 0;
  size_t len = cap;
  if (nvs_get_blob(h.get(), "cfg", buf, &len) != ESP_OK) return 0;
  return len;
}

esp_err_t save_config_payload(const uint8_t* buf, size_t len) {
  Handle h(NVS_READWRITE);
  if (!h.ok()) return ESP_FAIL;
  esp_err_t err = nvs_set_blob(h.get(), "cfg", buf, len);
  if (err == ESP_OK) err = nvs_commit(h.get());
  return err;
}

esp_err_t factory_reset() {
  Handle h(NVS_READWRITE);
  if (!h.ok()) return ESP_FAIL;
  nvs_erase_key(h.get(), "prov");
  nvs_erase_key(h.get(), "cfg");
  return nvs_commit(h.get());
}

}  // namespace config_store
