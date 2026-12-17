// Copied by esphome/sync_sources.py from firmware/lib/bleloc_core/src/bleloc_crypto.h. Do not edit here.
// SPDX-License-Identifier: Apache-2.0
// Crypto primitives used by the protocol. The target build implements them
// with mbedtls (src/crypto_mbedtls.cpp), host tests with crypto_portable.cpp.
#pragma once

#include <cstddef>
#include <cstdint>

namespace bleloc {

constexpr size_t kSha256Size = 32;

void sha256(const uint8_t* data, size_t len, uint8_t out[kSha256Size]);
void hmac_sha256(const uint8_t* key, size_t key_len, const uint8_t* data, size_t len,
                 uint8_t out[kSha256Size]);
// AES-128 single block encryption, key and block MSB first.
void aes128_encrypt_block(const uint8_t key[16], const uint8_t in[16], uint8_t out[16]);

// PBKDF2-HMAC-SHA256 with a 32-byte output (one block, RFC 8018).
void pbkdf2_sha256(const uint8_t* password, size_t password_len, const uint8_t* salt, size_t salt_len,
                   uint32_t iterations, uint8_t out[kSha256Size]);

// Constant-time comparison.
bool equal_ct(const uint8_t* a, const uint8_t* b, size_t len);

}  // namespace bleloc
