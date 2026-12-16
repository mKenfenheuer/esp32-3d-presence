// SPDX-License-Identifier: Apache-2.0
#include "improv.h"

#include <cstring>

namespace bleloc::improv {

namespace {
uint8_t checksum(const uint8_t* data, size_t len) {
  uint32_t sum = 0;
  for (size_t i = 0; i < len; ++i) sum += data[i];
  return uint8_t(sum);
}
}  // namespace

RpcBuffer::Result RpcBuffer::add(const uint8_t* data, size_t len) {
  if (len_ + len > sizeof(buf_)) {
    len_ = 0;
    return Result::Invalid;
  }
  std::memcpy(buf_ + len_, data, len);
  len_ += len;
  if (len_ < 2) return Result::Incomplete;
  const size_t total = 2 + size_t(buf_[1]) + 1;
  if (len_ < total) return Result::Incomplete;
  const bool ok = len_ == total && checksum(buf_, total - 1) == buf_[total - 1];
  len_ = 0;
  return ok ? Result::Complete : Result::Invalid;
}

bool parse_wifi_settings(const uint8_t* data, size_t len, char* ssid, size_t ssid_cap, char* password,
                         size_t password_cap) {
  if (len < 2) return false;
  const size_t ssid_len = data[0];
  if (ssid_len == 0 || ssid_len + 2 > len || ssid_len >= ssid_cap) return false;
  const size_t pass_len = data[1 + ssid_len];
  if (2 + ssid_len + pass_len != len || pass_len >= password_cap) return false;
  std::memcpy(ssid, data + 1, ssid_len);
  ssid[ssid_len] = 0;
  std::memcpy(password, data + 2 + ssid_len, pass_len);
  password[pass_len] = 0;
  return true;
}

size_t build_result(uint8_t command, const char* const* strings, size_t count, uint8_t* out, size_t cap) {
  size_t n = 2;
  for (size_t i = 0; i < count; ++i) {
    const size_t l = std::strlen(strings[i]);
    if (l > 255 || n + 1 + l + 1 > cap) return 0;
    out[n++] = uint8_t(l);
    std::memcpy(out + n, strings[i], l);
    n += l;
  }
  if (n - 2 > 255 || n + 1 > cap) return 0;
  out[0] = command;
  out[1] = uint8_t(n - 2);
  out[n] = checksum(out, n);
  return n + 1;
}

void service_data(State state, uint8_t capabilities, uint8_t out[6]) {
  out[0] = uint8_t(state);
  out[1] = capabilities;
  out[2] = out[3] = out[4] = out[5] = 0;
}

}  // namespace bleloc::improv
