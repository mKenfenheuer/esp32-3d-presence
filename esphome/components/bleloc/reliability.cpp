// Copied by esphome/sync_sources.py from firmware/lib/bleloc_core/src/reliability.cpp. Do not edit here.
// SPDX-License-Identifier: Apache-2.0
#include "reliability.h"

namespace bleloc {

constexpr uint32_t RetrySchedule::kDelaysMs[RetrySchedule::kMaxRepeats];

uint32_t RetrySchedule::delay_after_send(int send_index) {
  int i = send_index - 1;
  if (i < 0) i = 0;
  if (i >= kMaxRepeats) i = kMaxRepeats - 1;
  return kDelaysMs[i];
}

void RetrySchedule::start(uint32_t now_ms) {
  active_ = true;
  sends_ = 1;
  due_ms_ = now_ms + delay_after_send(sends_);
}

RetrySchedule::Action RetrySchedule::poll(uint32_t now_ms) {
  if (!active_ || !time_reached(now_ms, due_ms_)) return Action::Wait;
  if (sends_ > kMaxRepeats) {
    active_ = false;
    return Action::GiveUp;
  }
  ++sends_;
  due_ms_ = now_ms + delay_after_send(sends_);
  return Action::Resend;
}

ServerFrameGuard::Verdict ServerFrameGuard::check(uint32_t seq, uint32_t payload_session,
                                                  bool request_hello) const {
  // REQUEST_HELLO only makes the node send a HELLO. It is accepted with any
  // session and sequence number, so a restarted server can always recover.
  if (request_hello) return Verdict::Accept;
  if (payload_session != session_) return Verdict::WrongSession;
  if (have_seq_ && seq <= last_seq_) return Verdict::StaleSequence;
  return Verdict::Accept;
}

void ServerFrameGuard::commit(uint32_t seq) {
  if (!have_seq_ || seq > last_seq_) {
    last_seq_ = seq;
    have_seq_ = true;
  }
}

void PendingSeqs::add(uint32_t seq) {
  if (count_ < RetrySchedule::kMaxRepeats + 1) {
    seqs_[count_++] = seq;
  } else {
    for (size_t i = 1; i < count_; ++i) seqs_[i - 1] = seqs_[i];
    seqs_[count_ - 1] = seq;
  }
}

bool PendingSeqs::contains(uint32_t seq) const {
  for (size_t i = 0; i < count_; ++i)
    if (seqs_[i] == seq) return true;
  return false;
}

uint32_t DeviceTable::hash(const char* id) {
  uint32_t h = 2166136261u;  // FNV-1a
  for (; *id; ++id) {
    h ^= uint8_t(*id);
    h *= 16777619u;
  }
  return h;
}

bool DeviceTable::touch(const char* id, uint32_t now_ms) {
  const uint32_t h = hash(id);
  size_t oldest = 0;
  for (size_t i = 0; i < size_; ++i) {
    if (hashes_[i] == h) {
      last_seen_[i] = now_ms;
      return true;
    }
    if (int32_t(last_seen_[i] - last_seen_[oldest]) < 0) oldest = i;
  }
  if (size_ < capacity_) {
    hashes_[size_] = h;
    last_seen_[size_] = now_ms;
    ++size_;
    return true;
  }
  if (capacity_ == 0) return false;
  hashes_[oldest] = h;
  last_seen_[oldest] = now_ms;
  return false;
}

void DeviceTable::expire(uint32_t now_ms, uint32_t forget_ms) {
  size_t w = 0;
  for (size_t i = 0; i < size_; ++i) {
    if (now_ms - last_seen_[i] < forget_ms) {
      hashes_[w] = hashes_[i];
      last_seen_[w] = last_seen_[i];
      ++w;
    }
  }
  size_ = w;
}

size_t DeviceTable::active(uint32_t now_ms, uint32_t forget_ms) {
  expire(now_ms, forget_ms);
  return size_;
}

}  // namespace bleloc
