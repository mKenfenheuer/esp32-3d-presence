// Copied by esphome/sync_sources.py from firmware/lib/bleloc_core/src/hex.h. Do not edit here.
// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <cstddef>
#include <cstdint>

namespace bleloc {

// Parses exactly 2*len hex digits (upper or lower case). Whitespace and ':' are skipped.
bool parse_hex(const char* text, uint8_t* out, size_t len);
void to_hex(const uint8_t* data, size_t len, char* out);  // out needs 2*len+1 bytes

}  // namespace bleloc
