// SPDX-License-Identifier: Apache-2.0
// Target implementation of the protocol crypto with mbedtls (hardware accelerated).
#include "bleloc_crypto.h"
#include "mbedtls/aes.h"
#include "mbedtls/md.h"
#include "mbedtls/sha256.h"

namespace bleloc {

void sha256(const uint8_t* data, size_t len, uint8_t out[kSha256Size]) {
  mbedtls_sha256(data, len, out, 0);
}

void hmac_sha256(const uint8_t* key, size_t key_len, const uint8_t* data, size_t len,
                 uint8_t out[kSha256Size]) {
  mbedtls_md_hmac(mbedtls_md_info_from_type(MBEDTLS_MD_SHA256), key, key_len, data, len, out);
}

void aes128_encrypt_block(const uint8_t key[16], const uint8_t in[16], uint8_t out[16]) {
  mbedtls_aes_context ctx;
  mbedtls_aes_init(&ctx);
  mbedtls_aes_setkey_enc(&ctx, key, 128);
  mbedtls_aes_crypt_ecb(&ctx, MBEDTLS_AES_ENCRYPT, in, out);
  mbedtls_aes_free(&ctx);
}

}  // namespace bleloc
