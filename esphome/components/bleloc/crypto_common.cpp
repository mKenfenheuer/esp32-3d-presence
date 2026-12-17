// Copied by esphome/sync_sources.py from firmware/lib/bleloc_core/src/crypto_common.cpp. Do not edit here.
// SPDX-License-Identifier: Apache-2.0
#include "bleloc_crypto.h"

#include <cstring>

namespace bleloc {

bool equal_ct(const uint8_t* a, const uint8_t* b, size_t len) {
  uint8_t diff = 0;
  for (size_t i = 0; i < len; ++i) diff |= static_cast<uint8_t>(a[i] ^ b[i]);
  return diff == 0;
}

void pbkdf2_sha256(const uint8_t* password, size_t password_len, const uint8_t* salt, size_t salt_len,
                   uint32_t iterations, uint8_t out[kSha256Size]) {
  uint8_t block[64 + 4];
  if (salt_len > 64) salt_len = 64;
  std::memcpy(block, salt, salt_len);
  block[salt_len] = 0;
  block[salt_len + 1] = 0;
  block[salt_len + 2] = 0;
  block[salt_len + 3] = 1;  // INT(1): the only block we need
  uint8_t u[kSha256Size];
  hmac_sha256(password, password_len, block, salt_len + 4, u);
  std::memcpy(out, u, kSha256Size);
  for (uint32_t i = 1; i < iterations; ++i) {
    hmac_sha256(password, password_len, u, kSha256Size, u);
    for (size_t j = 0; j < kSha256Size; ++j) out[j] ^= u[j];
  }
}

}  // namespace bleloc
