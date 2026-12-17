// Copied by esphome/sync_sources.py from firmware/lib/bleloc_core/src/frame.cpp. Do not edit here.
// SPDX-License-Identifier: Apache-2.0
#include "frame.h"

#include <cstring>

#include "bleloc_crypto.h"

namespace bleloc {
namespace {

void put_u32(uint8_t* p, uint32_t v) {
  p[0] = uint8_t(v >> 24); p[1] = uint8_t(v >> 16); p[2] = uint8_t(v >> 8); p[3] = uint8_t(v);
}

uint32_t get_u32(const uint8_t* p) {
  return (uint32_t(p[0]) << 24) | (uint32_t(p[1]) << 16) | (uint32_t(p[2]) << 8) | uint32_t(p[3]);
}

}  // namespace

bool is_valid_type(uint8_t type) { return type >= 0x01 && type <= 0x07; }

size_t frame_encode(const FrameHeader& header, const uint8_t* payload, size_t payload_len,
                    const uint8_t key[kKeySize], uint8_t* out, size_t out_cap) {
  const size_t total = kFrameOverhead + payload_len;
  if (total > kMaxFrameSize || total > out_cap) return 0;
  out[0] = kMagic0;
  out[1] = kMagic1;
  out[2] = header.version;
  out[3] = static_cast<uint8_t>(header.type);
  std::memcpy(out + 4, header.node_id, kNodeIdSize);
  put_u32(out + 10, header.seq);
  put_u32(out + 14, header.timestamp);
  if (payload_len > 0) std::memmove(out + kHeaderSize, payload, payload_len);
  uint8_t mac[kSha256Size];
  hmac_sha256(key, kKeySize, out, kHeaderSize + payload_len, mac);
  std::memcpy(out + kHeaderSize + payload_len, mac, kHmacSize);
  return total;
}

FrameError frame_peek(const uint8_t* buf, size_t len, FrameHeader* header) {
  if (len < kFrameOverhead) return FrameError::TooShort;
  if (len > kMaxFrameSize) return FrameError::TooLong;
  if (buf[0] != kMagic0 || buf[1] != kMagic1) return FrameError::BadMagic;
  if (buf[2] != kProtocolVersion) return FrameError::BadVersion;
  if (!is_valid_type(buf[3])) return FrameError::BadType;
  header->version = buf[2];
  header->type = static_cast<FrameType>(buf[3]);
  std::memcpy(header->node_id, buf + 4, kNodeIdSize);
  header->seq = get_u32(buf + 10);
  header->timestamp = get_u32(buf + 14);
  return FrameError::Ok;
}

FrameError frame_decode(const uint8_t* buf, size_t len, const uint8_t key[kKeySize],
                        FrameHeader* header, const uint8_t** payload, size_t* payload_len) {
  FrameError err = frame_peek(buf, len, header);
  if (err != FrameError::Ok) return err;
  const size_t signed_len = len - kHmacSize;
  uint8_t mac[kSha256Size];
  hmac_sha256(key, kKeySize, buf, signed_len, mac);
  if (!equal_ct(mac, buf + signed_len, kHmacSize)) return FrameError::BadHmac;
  *payload = buf + kHeaderSize;
  *payload_len = signed_len - kHeaderSize;
  return FrameError::Ok;
}

uint32_t config_hash(const uint8_t* payload, size_t len) {
  uint8_t digest[kSha256Size];
  sha256(payload, len, digest);
  return get_u32(digest);
}

}  // namespace bleloc
