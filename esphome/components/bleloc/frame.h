// Copied by esphome/sync_sources.py from firmware/lib/bleloc_core/src/frame.h. Do not edit here.
// SPDX-License-Identifier: Apache-2.0
// Datagram framing per docs/protocol.md: header, protobuf payload, truncated HMAC.
#pragma once

#include <cstddef>
#include <cstdint>

namespace bleloc {

constexpr uint8_t kMagic0 = 'B';
constexpr uint8_t kMagic1 = 'P';
constexpr uint8_t kProtocolVersion = 1;
constexpr size_t kHeaderSize = 18;
constexpr size_t kHmacSize = 16;
constexpr size_t kFrameOverhead = kHeaderSize + kHmacSize;
constexpr size_t kMaxFrameSize = 1200;
constexpr size_t kMaxPayloadSize = kMaxFrameSize - kFrameOverhead;
constexpr size_t kKeySize = 32;
constexpr size_t kNodeIdSize = 6;
constexpr uint16_t kDefaultPort = 47900;

enum class FrameType : uint8_t {
  Measurements = 0x01,
  Heartbeat = 0x02,
  Hello = 0x03,
  Config = 0x04,
  Command = 0x05,
  Enrolled = 0x06,
  Ack = 0x07,
};

struct FrameHeader {
  uint8_t version = kProtocolVersion;
  FrameType type = FrameType::Ack;
  uint8_t node_id[kNodeIdSize] = {0};
  uint32_t seq = 0;
  uint32_t timestamp = 0;
};

enum class FrameError {
  Ok,
  TooShort,
  TooLong,
  BadMagic,
  BadVersion,
  BadType,
  BadHmac,
  BufferTooSmall,
};

// Writes header + payload + HMAC to out. Returns the frame length, 0 on error.
size_t frame_encode(const FrameHeader& header, const uint8_t* payload, size_t payload_len,
                    const uint8_t key[kKeySize], uint8_t* out, size_t out_cap);

// Parses and authenticates a frame. On success header, payload and payload_len
// describe the frame; payload points into buf.
FrameError frame_decode(const uint8_t* buf, size_t len, const uint8_t key[kKeySize],
                        FrameHeader* header, const uint8_t** payload, size_t* payload_len);

// Reads only the unauthenticated header, e.g. to check the node id first.
FrameError frame_peek(const uint8_t* buf, size_t len, FrameHeader* header);

// First four bytes of SHA-256 over the Config payload, big-endian.
uint32_t config_hash(const uint8_t* payload, size_t len);

bool is_valid_type(uint8_t type);

}  // namespace bleloc
