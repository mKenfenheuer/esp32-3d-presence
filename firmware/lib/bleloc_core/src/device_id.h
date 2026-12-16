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

enum class IdKind { None, Irk, IBeacon, FindMy, Mac, Rpa };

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
