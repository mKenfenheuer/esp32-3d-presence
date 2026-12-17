// Copied by esphome/sync_sources.py from firmware/lib/bleloc_core/src/device_id.h. Do not edit here.
// SPDX-License-Identifier: Apache-2.0
// Derives the device id of an advertisement, see docs/protocol.md "Device ids".
#pragma once

#include <cstddef>
#include <cstdint>

#include "irk.h"

namespace bleloc {

// Matches the nanopb limit of Measurement.device_id (incl. terminator).
constexpr size_t kDeviceIdSize = 64;
constexpr size_t kFindMyFragmentSize = 22;
constexpr size_t kNameSize = 30;

struct IrkEntry {
  char id[17];
  uint8_t irk[kIrkSize];
};

struct AdvInput {
  uint8_t addr[kAddrSize];  // MSB first
  bool random;              // false: public address
  const uint8_t* data;      // AD structures
  size_t len;
};

struct DeriveOptions {
  const IrkEntry* irks = nullptr;
  size_t irk_count = 0;
  bool report_unresolved_rpa = false;
};

// Values mirror the TrackerNetwork enum of proto/bleloc.proto.
enum class TrackerNetwork : uint8_t { None = 0, AppleFindMy = 1, GoogleFindHub = 2, Samsung = 3, Tile = 4, Dult = 5 };

enum class IdKind { None, Irk, IBeacon, FindMy, Tracker, Mac, Rpa };

struct DeviceInfo {
  IdKind kind = IdKind::None;
  char id[kDeviceIdSize] = {0};
  bool has_tx_power = false;
  int8_t tx_power = 0;
  bool findmy = false;
  uint8_t findmy_status = 0;
  uint8_t findmy_fragment[kFindMyFragmentSize] = {0};
  uint8_t findmy_fragment_len = 0;
  char name[kNameSize] = {0};
  uint16_t company_id = 0;  // company of the first manufacturer data, 0 = none
  // Location tracker recognized in the advertisement, independent of the id kind.
  TrackerNetwork tracker = TrackerNetwork::None;
  bool tracker_separated = false;
  uint8_t tracker_info = 0;
};

// Parsed contents of the advertisement that matter for identity.
struct AdvFields {
  bool has_tx_power_level = false;
  int8_t tx_power_level = 0;
  bool ibeacon = false;
  uint8_t ibeacon_uuid[16] = {0};
  uint16_t ibeacon_major = 0;
  uint16_t ibeacon_minor = 0;
  int8_t ibeacon_power = 0;
  bool findmy = false;
  uint8_t findmy_status = 0;
  uint8_t findmy_fragment[kFindMyFragmentSize] = {0};
  uint8_t findmy_fragment_len = 0;
  char name[kNameSize] = {0};
  uint16_t company_id = 0;
  bool fmdn = false;          // Google Find Hub: service data 0xFEAA, frame 0x40/0x41
  uint8_t fmdn_frame = 0;
  bool dult = false;          // DULT: service data 0xFCB2
  uint8_t dult_network = 0;
  uint8_t dult_flags = 0;
  bool smarttag = false;      // Samsung: service data 0xFD5A
  uint8_t smarttag_byte = 0;
  bool tile = false;          // Tile: 0xFEED / 0xFEEC as service data or service UUID
  // Tracker derived from the fields above (most specific network wins).
  TrackerNetwork tracker = TrackerNetwork::None;
  bool tracker_separated = false;
  uint8_t tracker_info = 0;
};

// Walks the AD structures. Malformed trailing data is ignored.
AdvFields parse_adv(const uint8_t* data, size_t len);

// Returns false if the advertisement is not reported (kind None).
bool derive_device(const AdvInput& in, const DeriveOptions& opt, DeviceInfo* out);

// Formats 6 address bytes as 12 lowercase hex digits plus terminator.
void format_addr(const uint8_t addr[kAddrSize], char out[13]);

// True if id starts with prefix (empty prefix never matches).
bool has_prefix(const char* id, const char* prefix);

}  // namespace bleloc
