// Copied by esphome/sync_sources.py from firmware/lib/bleloc_core/src/batch.h. Do not edit here.
// SPDX-License-Identifier: Apache-2.0
// Collects Measurement entries for one MEASUREMENTS frame and keeps the
// encoded payload within kMaxPayloadSize and the nanopb entry limit.
#pragma once

#include <cstddef>
#include <cstdint>

#include "bleloc.pb.h"
#include "frame.h"

namespace bleloc {

class MeasurementBatch {
 public:
  static constexpr size_t kMaxEntries =
      sizeof(bleloc_v1_Measurements::items) / sizeof(bleloc_v1_Measurement);

  MeasurementBatch() { clear(); }

  void clear();
  bool empty() const { return msg_.items_count == 0; }
  size_t count() const { return msg_.items_count; }
  size_t encoded_size() const { return encoded_; }
  uint32_t first_rx_ms() const { return first_rx_ms_; }

  // Size the entry adds to the payload (tag + length + body).
  static size_t entry_size(const bleloc_v1_Measurement& m);
  // True if the entry still fits; false means: flush first.
  bool fits(const bleloc_v1_Measurement& m) const;
  // Adds the entry if it fits. rx_ms is the reception time used for age_ms.
  bool add(const bleloc_v1_Measurement& m, uint32_t rx_ms);
  // Sets age_ms relative to frame_ts and encodes. Returns payload size, 0 on error.
  size_t encode(uint32_t frame_ts, uint8_t* out, size_t cap);

 private:
  bleloc_v1_Measurements msg_;
  uint32_t rx_ms_[kMaxEntries];
  size_t encoded_ = 0;
  uint32_t first_rx_ms_ = 0;
};

}  // namespace bleloc
