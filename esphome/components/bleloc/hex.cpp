// Copied by esphome/sync_sources.py from firmware/lib/bleloc_core/src/hex.cpp. Do not edit here.
// SPDX-License-Identifier: Apache-2.0
#include "hex.h"

namespace bleloc {
namespace {

int nibble(char c) {
  if (c >= '0' && c <= '9') return c - '0';
  if (c >= 'a' && c <= 'f') return c - 'a' + 10;
  if (c >= 'A' && c <= 'F') return c - 'A' + 10;
  return -1;
}

}  // namespace

bool parse_hex(const char* text, uint8_t* out, size_t len) {
  size_t n = 0;
  int high = -1;
  for (const char* p = text; *p; ++p) {
    if (*p == ' ' || *p == ':' || *p == '-' || *p == '\t' || *p == '\r' || *p == '\n') continue;
    const int v = nibble(*p);
    if (v < 0 || n >= len) return false;
    if (high < 0) {
      high = v;
    } else {
      out[n++] = uint8_t((high << 4) | v);
      high = -1;
    }
  }
  return n == len && high < 0;
}

void to_hex(const uint8_t* data, size_t len, char* out) {
  static const char kHex[] = "0123456789abcdef";
  for (size_t i = 0; i < len; ++i) {
    out[2 * i] = kHex[data[i] >> 4];
    out[2 * i + 1] = kHex[data[i] & 0x0f];
  }
  out[2 * len] = 0;
}

}  // namespace bleloc
