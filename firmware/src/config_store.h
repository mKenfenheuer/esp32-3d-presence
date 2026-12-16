// SPDX-License-Identifier: Apache-2.0
// Persistent node state in NVS: provisioning data, boot counter, last Config.
#pragma once

#include <cstddef>
#include <cstdint>

#include "esp_err.h"
#include "frame.h"

struct Provisioning {
  static constexpr uint8_t kVersion = 2;
  static constexpr size_t kSaltSize = 16;

  uint8_t version = kVersion;
  char ssid[33] = {0};
  char password[65] = {0};
  char server_host[64] = {0};  // empty: discover via mDNS
  uint16_t server_port = bleloc::kDefaultPort;
  bool has_key = false;
  uint8_t key[bleloc::kKeySize] = {0};
  char name[33] = {0};
  // Web UI admin password: PBKDF2-HMAC-SHA256(password, salt). No password: the UI is open.
  bool has_admin = false;
  uint8_t admin_salt[kSaltSize] = {0};
  uint8_t admin_hash[32] = {0};
  // WPA2 passphrase of the fallback hotspot (8..63 characters). Empty: open hotspot.
  char ap_password[64] = {0};

  // Complete enough to run: a key, and WLAN credentials unless the board uses Ethernet.
  bool complete() const;
  // WLAN credentials present (always false on Ethernet boards).
  bool has_wifi() const;
  void set_admin_password(const char* password);
  bool check_admin_password(const char* password) const;
};

namespace config_store {

esp_err_t init();
bool load_provisioning(Provisioning* out);
esp_err_t save_provisioning(const Provisioning& p);
// Increments and returns the persisted boot counter.
uint32_t next_boot_count();
// Returns the stored Config payload length, 0 if none.
size_t load_config_payload(uint8_t* buf, size_t cap);
esp_err_t save_config_payload(const uint8_t* buf, size_t len);
// Erases provisioning and config; keeps the boot counter (replay protection).
esp_err_t factory_reset();

}  // namespace config_store
