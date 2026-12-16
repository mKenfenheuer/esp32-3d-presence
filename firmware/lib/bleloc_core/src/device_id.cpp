// SPDX-License-Identifier: Apache-2.0
#include "device_id.h"

#include <cstdio>
#include <cstring>

namespace bleloc {
namespace {

constexpr uint8_t kAdShortName = 0x08;
constexpr uint8_t kAdCompleteName = 0x09;
constexpr uint8_t kAdTxPowerLevel = 0x0A;
constexpr uint8_t kAdManufacturer = 0xFF;
constexpr uint16_t kCompanyApple = 0x004C;
constexpr uint8_t kAppleIBeacon = 0x02;
constexpr uint8_t kAppleFindMy = 0x12;

void parse_apple(const uint8_t* p, size_t len, AdvFields* f) {
  // Apple manufacturer data is a sequence of (type, length, value) items.
  size_t i = 0;
  while (i + 2 <= len) {
    const uint8_t type = p[i];
    const uint8_t item_len = p[i + 1];
    const uint8_t* v = p + i + 2;
    if (i + 2 + item_len > len) break;
    if (type == kAppleIBeacon && item_len == 0x15) {
      f->ibeacon = true;
      std::memcpy(f->ibeacon_uuid, v, 16);
      f->ibeacon_major = uint16_t((v[16] << 8) | v[17]);
      f->ibeacon_minor = uint16_t((v[18] << 8) | v[19]);
      f->ibeacon_power = static_cast<int8_t>(v[20]);
    } else if (type == kAppleFindMy && item_len >= 1) {
      // Long form (separated from owner): status, key bytes 6..27, key bits, hint.
      // Short form (near owner): status, key bits.
      f->findmy = true;
      f->findmy_status = v[0];
      if (item_len >= 1 + kFindMyFragmentSize) {
        std::memcpy(f->findmy_fragment, v + 1, kFindMyFragmentSize);
        f->findmy_fragment_len = kFindMyFragmentSize;
      }
    }
    i += 2 + item_len;
  }
}

}  // namespace

AdvFields parse_adv(const uint8_t* data, size_t len) {
  AdvFields f;
  size_t i = 0;
  while (i < len) {
    const uint8_t field_len = data[i];
    if (field_len == 0 || i + 1 + field_len > len) break;
    const uint8_t type = data[i + 1];
    const uint8_t* v = data + i + 2;
    const size_t vlen = field_len - 1;
    switch (type) {
      case kAdTxPowerLevel:
        if (vlen >= 1) {
          f.has_tx_power_level = true;
          f.tx_power_level = static_cast<int8_t>(v[0]);
        }
        break;
      case kAdShortName:
      case kAdCompleteName:
        if (type == kAdCompleteName || f.name[0] == 0) {
          size_t n = vlen < kNameSize - 1 ? vlen : kNameSize - 1;
          std::memcpy(f.name, v, n);
          f.name[n] = 0;
        }
        break;
      case kAdManufacturer:
        if (vlen >= 2) {
          const uint16_t company = uint16_t(v[0] | (v[1] << 8));
          if (f.company_id == 0) f.company_id = company;
          if (company == kCompanyApple) parse_apple(v + 2, vlen - 2, &f);
        }
        break;
      default:
        break;
    }
    i += 1 + field_len;
  }
  return f;
}

void format_addr(const uint8_t addr[kAddrSize], char out[13]) {
  static const char kHex[] = "0123456789abcdef";
  for (size_t i = 0; i < kAddrSize; ++i) {
    out[2 * i] = kHex[addr[i] >> 4];
    out[2 * i + 1] = kHex[addr[i] & 0x0f];
  }
  out[12] = 0;
}

bool has_prefix(const char* id, const char* prefix) {
  const size_t n = std::strlen(prefix);
  return n > 0 && std::strncmp(id, prefix, n) == 0;
}

bool derive_device(const AdvInput& in, const DeriveOptions& opt, DeviceInfo* out) {
  *out = DeviceInfo();
  const AdvFields f = parse_adv(in.data, in.len);
  std::memcpy(out->name, f.name, sizeof(out->name));
  out->company_id = f.company_id;
  if (f.has_tx_power_level) {
    out->has_tx_power = true;
    out->tx_power = f.tx_power_level;
  }

  char addr_hex[13];
  format_addr(in.addr, addr_hex);
  const RandomAddrKind rkind = in.random ? random_addr_kind(in.addr) : RandomAddrKind::Static;
  const bool is_rpa = in.random && rkind == RandomAddrKind::Resolvable;

  // 1. Resolvable private address with a known IRK.
  if (is_rpa) {
    for (size_t i = 0; i < opt.irk_count; ++i) {
      if (irk_resolves(opt.irks[i].irk, in.addr)) {
        out->kind = IdKind::Irk;
        std::snprintf(out->id, sizeof(out->id), "irk:%s", opt.irks[i].id);
        return true;
      }
    }
  }

  // 2. iBeacon. The id needs up to 56 characters and fits the 64-byte buffer.
  if (f.ibeacon) {
    const uint8_t* u = f.ibeacon_uuid;
    const int n = std::snprintf(
        out->id, sizeof(out->id),
        "ibeacon:%02x%02x%02x%02x-%02x%02x-%02x%02x-%02x%02x-%02x%02x%02x%02x%02x%02x-%u-%u",
        u[0], u[1], u[2], u[3], u[4], u[5], u[6], u[7], u[8], u[9], u[10], u[11], u[12], u[13],
        u[14], u[15], unsigned(f.ibeacon_major), unsigned(f.ibeacon_minor));
    if (n < 0 || size_t(n) >= sizeof(out->id)) {
      out->id[0] = 0;
      return false;
    }
    out->kind = IdKind::IBeacon;
    out->has_tx_power = true;
    out->tx_power = f.ibeacon_power;
    return true;
  }

  // 3. Apple Find My.
  if (f.findmy) {
    out->kind = IdKind::FindMy;
    out->findmy = true;
    out->findmy_status = f.findmy_status;
    std::memcpy(out->findmy_fragment, f.findmy_fragment, kFindMyFragmentSize);
    out->findmy_fragment_len = f.findmy_fragment_len;
    std::snprintf(out->id, sizeof(out->id), "findmy:%s", addr_hex);
    return true;
  }

  // 4. Public or static random address.
  if (!in.random || rkind == RandomAddrKind::Static) {
    out->kind = IdKind::Mac;
    std::snprintf(out->id, sizeof(out->id), "mac:%s", addr_hex);
    return true;
  }

  // 5. Unresolved resolvable private address, only on request.
  if (is_rpa && opt.report_unresolved_rpa) {
    out->kind = IdKind::Rpa;
    std::snprintf(out->id, sizeof(out->id), "rpa:%s", addr_hex);
    return true;
  }

  return false;
}

}  // namespace bleloc
