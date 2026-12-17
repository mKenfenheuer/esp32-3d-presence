// Copied by esphome/sync_sources.py from firmware/lib/bleloc_core/src/batch.cpp. Do not edit here.
// SPDX-License-Identifier: Apache-2.0
#include "batch.h"

#include "pb_encode.h"

namespace bleloc {
namespace {

size_t varint_size(size_t v) {
  size_t n = 1;
  while (v >= 0x80) {
    v >>= 7;
    ++n;
  }
  return n;
}

}  // namespace

void MeasurementBatch::clear() {
  msg_ = bleloc_v1_Measurements_init_zero;
  encoded_ = 0;
  first_rx_ms_ = 0;
}

size_t MeasurementBatch::entry_size(const bleloc_v1_Measurement& m) {
  // age_ms is filled in at encode time; reserve its worst case of 5 bytes + tag.
  bleloc_v1_Measurement probe = m;
  probe.age_ms = 0xFFFFFFFFu;
  size_t body = 0;
  if (!pb_get_encoded_size(&body, bleloc_v1_Measurement_fields, &probe)) return kMaxPayloadSize + 1;
  return 1 + varint_size(body) + body;
}

bool MeasurementBatch::fits(const bleloc_v1_Measurement& m) const {
  return msg_.items_count < kMaxEntries && encoded_ + entry_size(m) <= kMaxPayloadSize;
}

bool MeasurementBatch::add(const bleloc_v1_Measurement& m, uint32_t rx_ms) {
  if (!fits(m)) return false;
  if (msg_.items_count == 0) first_rx_ms_ = rx_ms;
  rx_ms_[msg_.items_count] = rx_ms;
  msg_.items[msg_.items_count++] = m;
  encoded_ += entry_size(m);
  return true;
}

size_t MeasurementBatch::encode(uint32_t frame_ts, uint8_t* out, size_t cap) {
  for (size_t i = 0; i < msg_.items_count; ++i) {
    const uint32_t age = frame_ts - rx_ms_[i];
    msg_.items[i].age_ms = int32_t(age) < 0 ? 0 : age;
  }
  pb_ostream_t stream = pb_ostream_from_buffer(out, cap);
  if (!pb_encode(&stream, bleloc_v1_Measurements_fields, &msg_)) return 0;
  return stream.bytes_written;
}

}  // namespace bleloc
