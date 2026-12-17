// Copied by esphome/sync_sources.py from firmware/lib/bleloc_core/src/irk.cpp. Do not edit here.
// SPDX-License-Identifier: Apache-2.0
#include "irk.h"

#include <cstring>

#include "bleloc_crypto.h"

namespace bleloc {

RandomAddrKind random_addr_kind(const uint8_t addr[kAddrSize]) {
  switch (addr[0] >> 6) {
    case 0: return RandomAddrKind::NonResolvable;
    case 1: return RandomAddrKind::Resolvable;
    case 2: return RandomAddrKind::Reserved;
    default: return RandomAddrKind::Static;
  }
}

void irk_ah(const uint8_t irk[kIrkSize], const uint8_t prand[3], uint8_t hash[3]) {
  uint8_t block[16] = {0};
  std::memcpy(block + 13, prand, 3);
  uint8_t out[16];
  aes128_encrypt_block(irk, block, out);
  std::memcpy(hash, out + 13, 3);
}

bool irk_resolves(const uint8_t irk[kIrkSize], const uint8_t addr[kAddrSize]) {
  if (random_addr_kind(addr) != RandomAddrKind::Resolvable) return false;
  uint8_t hash[3];
  irk_ah(irk, addr, hash);
  return std::memcmp(hash, addr + 3, 3) == 0;
}

void reverse_bytes(const uint8_t* in, uint8_t* out, size_t len) {
  // Works in place as well.
  for (size_t i = 0; i < len / 2; ++i) {
    uint8_t a = in[i];
    uint8_t b = in[len - 1 - i];
    out[i] = b;
    out[len - 1 - i] = a;
  }
  if (len % 2) out[len / 2] = in[len / 2];
}

}  // namespace bleloc
