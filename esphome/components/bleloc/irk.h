// Copied by esphome/sync_sources.py from firmware/lib/bleloc_core/src/irk.h. Do not edit here.
// SPDX-License-Identifier: Apache-2.0
// Resolvable private address resolution, Bluetooth Core Spec Vol 3 Part H 2.2.2.
// Addresses and IRKs are MSB first (as printed).
#pragma once

#include <cstddef>
#include <cstdint>

namespace bleloc {

constexpr size_t kIrkSize = 16;
constexpr size_t kAddrSize = 6;

// Random address sub-types, taken from the two most significant bits.
enum class RandomAddrKind { NonResolvable, Resolvable, Reserved, Static };

RandomAddrKind random_addr_kind(const uint8_t addr[kAddrSize]);

// ah(k, r) = e(k, 0^104 || r) mod 2^24. Writes three bytes MSB first.
void irk_ah(const uint8_t irk[kIrkSize], const uint8_t prand[3], uint8_t hash[3]);

// True if the resolvable private address belongs to the IRK.
bool irk_resolves(const uint8_t irk[kIrkSize], const uint8_t addr[kAddrSize]);

// Converts between MSB-first and LSB-first (NimBLE) byte order.
void reverse_bytes(const uint8_t* in, uint8_t* out, size_t len);

}  // namespace bleloc
