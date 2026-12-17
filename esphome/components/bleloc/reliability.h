// Copied by esphome/sync_sources.py from firmware/lib/bleloc_core/src/reliability.h. Do not edit here.
// SPDX-License-Identifier: Apache-2.0
// Retry schedule and replay protection for the node side of the protocol.
#pragma once

#include <cstddef>
#include <cstdint>

#include "frame.h"

namespace bleloc {

// True if time a is at or after time b (wrap-safe for 32-bit millisecond clocks).
inline bool time_reached(uint32_t now, uint32_t due) { return int32_t(now - due) >= 0; }

// A frame that needs an acknowledgement is sent once and repeated up to five
// times after 250 ms, 500 ms, 1 s, 2 s and 4 s. After the last repeat the
// sender waits another 4 s before it gives up.
class RetrySchedule {
 public:
  static constexpr int kMaxRepeats = 5;
  static constexpr uint32_t kDelaysMs[kMaxRepeats] = {250, 500, 1000, 2000, 4000};

  enum class Action { Wait, Resend, GiveUp };

  void start(uint32_t now_ms);
  Action poll(uint32_t now_ms);
  void stop() { active_ = false; }
  bool active() const { return active_; }
  int sends() const { return sends_; }
  static uint32_t delay_after_send(int send_index);  // 1-based

 private:
  bool active_ = false;
  int sends_ = 0;
  uint32_t due_ms_ = 0;
};

// Node-side validation of frames from the server (docs/protocol.md,
// "Sessions and replay protection").
class ServerFrameGuard {
 public:
  enum class Verdict { Accept, StaleSequence, WrongSession };

  explicit ServerFrameGuard(uint32_t session = 0) : session_(session) {}

  void reset(uint32_t session) {
    session_ = session;
    have_seq_ = false;
    last_seq_ = 0;
  }
  uint32_t session() const { return session_; }

  // payload_session: the session field of Config, Command or Ack.
  // request_hello: Command with action REQUEST_HELLO, accepted with any session.
  Verdict check(uint32_t seq, uint32_t payload_session, bool request_hello) const;
  // Call after a frame was accepted and processed.
  void commit(uint32_t seq);

 private:
  uint32_t session_;
  bool have_seq_ = false;
  uint32_t last_seq_ = 0;
};

// Remembers the sequence numbers of all copies of a repeated frame, so an
// acknowledgement for any copy completes it.
class PendingSeqs {
 public:
  void clear() { count_ = 0; }
  void add(uint32_t seq);
  bool contains(uint32_t seq) const;

 private:
  uint32_t seqs_[RetrySchedule::kMaxRepeats + 1] = {0};
  size_t count_ = 0;
};

// Set of recently seen device ids with fixed capacity (fingerprint table).
// Used for the tracked_devices statistic and to forget idle devices.
class DeviceTable {
 public:
  DeviceTable(uint32_t* hashes, uint32_t* last_seen, size_t capacity)
      : hashes_(hashes), last_seen_(last_seen), capacity_(capacity) {}

  // Returns false if the table is full of active entries and the oldest was evicted.
  bool touch(const char* id, uint32_t now_ms);
  size_t active(uint32_t now_ms, uint32_t forget_ms);
  void expire(uint32_t now_ms, uint32_t forget_ms);
  size_t size() const { return size_; }

  static uint32_t hash(const char* id);

 private:
  uint32_t* hashes_;
  uint32_t* last_seen_;
  size_t capacity_;
  size_t size_ = 0;
};

}  // namespace bleloc
