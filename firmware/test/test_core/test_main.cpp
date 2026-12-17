// SPDX-License-Identifier: Apache-2.0
// Host tests for the protocol core: pio test -e native
#include <unity.h>

#include <cstring>

#include "batch.h"
#include "bleloc.pb.h"
#include "bleloc_crypto.h"
#include "device_id.h"
#include "frame.h"
#include "hex.h"
#include "improv.h"
#include "irk.h"
#include "pb_decode.h"
#include "pb_encode.h"
#include "reliability.h"
#include "web_util.h"

using namespace bleloc;

namespace {

void assert_hex(const char* expected, const uint8_t* data, size_t len) {
  char buf[2600];
  TEST_ASSERT_TRUE(2 * len + 1 <= sizeof(buf));
  to_hex(data, len, buf);
  TEST_ASSERT_EQUAL_STRING(expected, buf);
}

// Builds an advertisement: flags + manufacturer data (company LSB first).
size_t build_mfg_adv(uint8_t* out, uint16_t company, const uint8_t* mfg, size_t mfg_len) {
  size_t n = 0;
  out[n++] = 2; out[n++] = 0x01; out[n++] = 0x06;
  out[n++] = uint8_t(mfg_len + 3);
  out[n++] = 0xFF;
  out[n++] = uint8_t(company & 0xff);
  out[n++] = uint8_t(company >> 8);
  std::memcpy(out + n, mfg, mfg_len);
  return n + mfg_len;
}

// Builds an advertisement: flags + 16-bit service data (UUID LSB first).
size_t build_svc_adv(uint8_t* out, uint16_t uuid, const uint8_t* data, size_t data_len) {
  size_t n = 0;
  out[n++] = 2; out[n++] = 0x01; out[n++] = 0x06;
  out[n++] = uint8_t(data_len + 3);
  out[n++] = 0x16;
  out[n++] = uint8_t(uuid & 0xff);
  out[n++] = uint8_t(uuid >> 8);
  std::memcpy(out + n, data, data_len);
  return n + data_len;
}

const uint8_t kSpecIrk[16] = {0xec, 0x02, 0x34, 0xa3, 0x57, 0xc8, 0xad, 0x05,
                              0x34, 0x10, 0x10, 0xa6, 0x0a, 0x39, 0x7d, 0x9b};

}  // namespace

void setUp() {}
void tearDown() {}

// ---------------------------------------------------------------- crypto

void test_sha256_abc() {
  uint8_t out[32];
  sha256(reinterpret_cast<const uint8_t*>("abc"), 3, out);
  assert_hex("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", out, 32);
}

void test_sha256_two_blocks() {
  const char* msg = "abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq";
  uint8_t out[32];
  sha256(reinterpret_cast<const uint8_t*>(msg), std::strlen(msg), out);
  assert_hex("248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1", out, 32);
}

void test_hmac_rfc4231_case2() {
  const char* key = "Jefe";
  const char* data = "what do ya want for nothing?";
  uint8_t out[32];
  hmac_sha256(reinterpret_cast<const uint8_t*>(key), 4, reinterpret_cast<const uint8_t*>(data),
              std::strlen(data), out);
  assert_hex("5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843", out, 32);
}

void test_aes128_fips197() {
  uint8_t key[16], pt[16], out[16];
  TEST_ASSERT_TRUE(parse_hex("000102030405060708090a0b0c0d0e0f", key, 16));
  TEST_ASSERT_TRUE(parse_hex("00112233445566778899aabbccddeeff", pt, 16));
  aes128_encrypt_block(key, pt, out);
  assert_hex("69c4e0d86a7b0430d8cdb78070b4c55a", out, 16);
}

// ---------------------------------------------------------------- IRK

void test_ah_spec_vector() {
  const uint8_t prand[3] = {0x70, 0x81, 0x94};
  uint8_t hash[3];
  irk_ah(kSpecIrk, prand, hash);
  assert_hex("0dfbaa", hash, 3);
}

void test_irk_resolves_address() {
  const uint8_t addr[6] = {0x70, 0x81, 0x94, 0x0d, 0xfb, 0xaa};
  TEST_ASSERT_TRUE(irk_resolves(kSpecIrk, addr));
  const uint8_t other[6] = {0x70, 0x81, 0x94, 0x0d, 0xfb, 0xab};
  TEST_ASSERT_FALSE(irk_resolves(kSpecIrk, other));
  // Same hash but static random address: not an RPA.
  const uint8_t stat[6] = {0xf0, 0x81, 0x94, 0x0d, 0xfb, 0xaa};
  TEST_ASSERT_FALSE(irk_resolves(kSpecIrk, stat));
}

void test_reverse_bytes() {
  uint8_t le[16];
  reverse_bytes(kSpecIrk, le, 16);
  TEST_ASSERT_EQUAL_HEX8(0x9b, le[0]);
  TEST_ASSERT_EQUAL_HEX8(0xec, le[15]);
  reverse_bytes(le, le, 16);
  TEST_ASSERT_EQUAL_MEMORY(kSpecIrk, le, 16);
}

// ---------------------------------------------------------------- frame

void test_heartbeat_payload_vector() {
  bleloc_v1_Heartbeat hb = bleloc_v1_Heartbeat_init_zero;
  std::strcpy(hb.firmware, "0.1.0");
  hb.uptime_s = 42;
  uint8_t buf[64];
  pb_ostream_t s = pb_ostream_from_buffer(buf, sizeof(buf));
  TEST_ASSERT_TRUE(pb_encode(&s, bleloc_v1_Heartbeat_fields, &hb));
  assert_hex("0a05302e312e30102a", buf, s.bytes_written);
}

void test_frame_vector() {
  uint8_t key[32];
  for (int i = 0; i < 32; ++i) key[i] = uint8_t(i);
  uint8_t payload[9];
  TEST_ASSERT_TRUE(parse_hex("0a05302e312e30102a", payload, sizeof(payload)));
  FrameHeader h;
  h.type = FrameType::Heartbeat;
  TEST_ASSERT_TRUE(parse_hex("240ac4123456", h.node_id, 6));
  h.seq = 7;
  h.timestamp = 123456;
  uint8_t frame[64];
  const size_t n = frame_encode(h, payload, sizeof(payload), key, frame, sizeof(frame));
  TEST_ASSERT_EQUAL(18 + 9 + 16, n);
  assert_hex(
      "42500102240ac4123456000000070001e2400a05302e312e30102aa46cbeafc83dd1f24e7d5cb56eac7ff0",
      frame, n);

  FrameHeader d;
  const uint8_t* p = nullptr;
  size_t plen = 0;
  TEST_ASSERT_EQUAL(int(FrameError::Ok), int(frame_decode(frame, n, key, &d, &p, &plen)));
  TEST_ASSERT_EQUAL(int(FrameType::Heartbeat), int(d.type));
  TEST_ASSERT_EQUAL_UINT32(7, d.seq);
  TEST_ASSERT_EQUAL_UINT32(123456, d.timestamp);
  TEST_ASSERT_EQUAL(9, plen);
  TEST_ASSERT_EQUAL_MEMORY(payload, p, 9);
}

void test_frame_rejects_tampering() {
  uint8_t key[32] = {1};
  FrameHeader h;
  h.type = FrameType::Ack;
  uint8_t frame[64];
  const uint8_t payload[3] = {0x10, 0x05, 0x18};
  const size_t n = frame_encode(h, payload, 3, key, frame, sizeof(frame));
  FrameHeader d;
  const uint8_t* p;
  size_t plen;
  frame[19] ^= 0x01;
  TEST_ASSERT_EQUAL(int(FrameError::BadHmac), int(frame_decode(frame, n, key, &d, &p, &plen)));
  frame[19] ^= 0x01;
  uint8_t other[32] = {2};
  TEST_ASSERT_EQUAL(int(FrameError::BadHmac), int(frame_decode(frame, n, other, &d, &p, &plen)));
  TEST_ASSERT_EQUAL(int(FrameError::TooShort), int(frame_decode(frame, 20, key, &d, &p, &plen)));
  frame[0] = 'X';
  TEST_ASSERT_EQUAL(int(FrameError::BadMagic), int(frame_decode(frame, n, key, &d, &p, &plen)));
}

void test_frame_size_limit() {
  uint8_t key[32] = {0};
  FrameHeader h;
  static uint8_t payload[kMaxPayloadSize + 1];
  static uint8_t frame[kMaxFrameSize + 64];
  TEST_ASSERT_EQUAL(kMaxFrameSize, frame_encode(h, payload, kMaxPayloadSize, key, frame, sizeof(frame)));
  TEST_ASSERT_EQUAL(0, frame_encode(h, payload, kMaxPayloadSize + 1, key, frame, sizeof(frame)));
}

void test_config_hash_vector() {
  uint8_t payload[9];
  TEST_ASSERT_TRUE(parse_hex("0a05302e312e30102a", payload, sizeof(payload)));
  TEST_ASSERT_EQUAL_HEX32(0x83cc9efc, config_hash(payload, sizeof(payload)));
}

// ---------------------------------------------------------------- device ids

void test_device_id_ibeacon() {
  uint8_t mfg[23] = {0x02, 0x15};
  TEST_ASSERT_TRUE(parse_hex("e2c56db5dffb48d2b060d0f5a71096e0", mfg + 2, 16));
  mfg[18] = 0x00; mfg[19] = 0x01;  // major 1
  mfg[20] = 0x01; mfg[21] = 0x02;  // minor 258
  mfg[22] = uint8_t(-59);
  uint8_t adv[31];
  const size_t len = build_mfg_adv(adv, 0x004C, mfg, sizeof(mfg));
  AdvInput in{{0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc}, true, adv, len};
  DeviceInfo info;
  TEST_ASSERT_TRUE(derive_device(in, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL(int(IdKind::IBeacon), int(info.kind));
  TEST_ASSERT_EQUAL_STRING("ibeacon:e2c56db5-dffb-48d2-b060-d0f5a71096e0-1-258", info.id);
  TEST_ASSERT_TRUE(info.has_tx_power);
  TEST_ASSERT_EQUAL_INT8(-59, info.tx_power);
}

void test_device_id_ibeacon_longest_form_fits() {
  uint8_t mfg[23] = {0x02, 0x15};
  std::memset(mfg + 2, 0xab, 16);
  mfg[18] = 0xff; mfg[19] = 0xff; mfg[20] = 0xff; mfg[21] = 0xff;
  uint8_t adv[31];
  const size_t len = build_mfg_adv(adv, 0x004C, mfg, sizeof(mfg));
  AdvInput in{{0xc0, 0, 0, 0, 0, 1}, true, adv, len};
  DeviceInfo info;
  // The longest iBeacon id has 56 characters; it fits the 64-byte nanopb buffer.
  TEST_ASSERT_TRUE(derive_device(in, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL_STRING("ibeacon:abababab-abab-abab-abab-abababababab-65535-65535", info.id);
}

void test_device_id_findmy_long_form() {
  uint8_t mfg[27] = {0x12, 0x19, 0x10};
  for (int i = 0; i < 22; ++i) mfg[3 + i] = uint8_t(0xa0 + i);
  mfg[25] = 0x01; mfg[26] = 0x00;
  uint8_t adv[31];
  const size_t len = build_mfg_adv(adv, 0x004C, mfg, sizeof(mfg));
  AdvInput in{{0xd1, 0x22, 0x33, 0x44, 0x55, 0x66}, true, adv, len};
  DeviceInfo info;
  TEST_ASSERT_TRUE(derive_device(in, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL(int(IdKind::FindMy), int(info.kind));
  TEST_ASSERT_EQUAL_STRING("findmy:d12233445566", info.id);
  TEST_ASSERT_EQUAL_HEX8(0x10, info.findmy_status);
  TEST_ASSERT_EQUAL(22, info.findmy_fragment_len);
  TEST_ASSERT_EQUAL_HEX8(0xa0, info.findmy_fragment[0]);
  TEST_ASSERT_EQUAL_HEX8(0xb5, info.findmy_fragment[21]);
}

void test_device_id_findmy_short_form() {
  const uint8_t mfg[4] = {0x12, 0x02, 0x24, 0x01};
  uint8_t adv[31];
  const size_t len = build_mfg_adv(adv, 0x004C, mfg, sizeof(mfg));
  AdvInput in{{0xd1, 0x22, 0x33, 0x44, 0x55, 0x66}, true, adv, len};
  DeviceInfo info;
  TEST_ASSERT_TRUE(derive_device(in, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL_STRING("findmy:d12233445566", info.id);
  TEST_ASSERT_EQUAL(0, info.findmy_fragment_len);
}

void test_device_id_mac_and_tx_power_and_name() {
  const uint8_t adv[] = {2, 0x01, 0x06, 2, 0x0A, 0xF4, 5, 0x09, 'T', 'a', 'g', '1'};
  AdvInput pub{{0x24, 0x0a, 0xc4, 0x12, 0x34, 0x56}, false, adv, sizeof(adv)};
  DeviceInfo info;
  TEST_ASSERT_TRUE(derive_device(pub, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL_STRING("mac:240ac4123456", info.id);
  TEST_ASSERT_TRUE(info.has_tx_power);
  TEST_ASSERT_EQUAL_INT8(-12, info.tx_power);
  TEST_ASSERT_EQUAL_STRING("Tag1", info.name);

  AdvInput stat{{0xc4, 0x0a, 0xc4, 0x12, 0x34, 0x56}, true, adv, sizeof(adv)};
  TEST_ASSERT_TRUE(derive_device(stat, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL_STRING("mac:c40ac4123456", info.id);
}

void test_device_id_company() {
  // Samsung manufacturer data (0x0075) first, then Apple: the first one wins.
  const uint8_t adv[] = {2, 0x01, 0x06, 4, 0xFF, 0x75, 0x00, 0x42, 4, 0xFF, 0x4C, 0x00, 0x10};
  AdvInput pub{{0x24, 0x0a, 0xc4, 0x12, 0x34, 0x56}, false, adv, sizeof(adv)};
  DeviceInfo info;
  TEST_ASSERT_TRUE(derive_device(pub, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL_UINT16(0x0075, info.company_id);

  const uint8_t plain[] = {2, 0x01, 0x06};
  AdvInput none{{0x24, 0x0a, 0xc4, 0x12, 0x34, 0x56}, false, plain, sizeof(plain)};
  TEST_ASSERT_TRUE(derive_device(none, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL_UINT16(0, info.company_id);
}

void test_device_id_rpa() {
  const uint8_t adv[] = {2, 0x01, 0x1a};
  IrkEntry irks[2] = {};
  std::strcpy(irks[0].id, "other");
  std::memset(irks[0].irk, 0x11, 16);
  std::strcpy(irks[1].id, "phone1");
  std::memcpy(irks[1].irk, kSpecIrk, 16);
  DeriveOptions opt;
  opt.irks = irks;
  opt.irk_count = 2;

  AdvInput rpa{{0x70, 0x81, 0x94, 0x0d, 0xfb, 0xaa}, true, adv, sizeof(adv)};
  DeviceInfo info;
  TEST_ASSERT_TRUE(derive_device(rpa, opt, &info));
  TEST_ASSERT_EQUAL_STRING("irk:phone1", info.id);

  AdvInput unknown{{0x70, 0x81, 0x94, 0x0d, 0xfb, 0xab}, true, adv, sizeof(adv)};
  TEST_ASSERT_FALSE(derive_device(unknown, opt, &info));
  opt.report_unresolved_rpa = true;
  TEST_ASSERT_TRUE(derive_device(unknown, opt, &info));
  TEST_ASSERT_EQUAL_STRING("rpa:7081940dfbab", info.id);

  AdvInput nrpa{{0x30, 0x81, 0x94, 0x0d, 0xfb, 0xab}, true, adv, sizeof(adv)};
  TEST_ASSERT_FALSE(derive_device(nrpa, opt, &info));
}

void test_device_id_malformed_adv() {
  const uint8_t adv[] = {2, 0x01, 0x06, 30, 0xFF, 0x4c, 0x00};  // length beyond buffer
  AdvInput in{{0x24, 0, 0, 0, 0, 1}, false, adv, sizeof(adv)};
  DeviceInfo info;
  TEST_ASSERT_TRUE(derive_device(in, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL_STRING("mac:240000000001", info.id);
}

void test_has_prefix() {
  TEST_ASSERT_TRUE(has_prefix("mac:0011", "mac:"));
  TEST_ASSERT_FALSE(has_prefix("irk:x", "mac:"));
  TEST_ASSERT_FALSE(has_prefix("irk:x", ""));
}

// ---------------------------------------------------------------- trackers

void test_tracker_none_for_plain_device() {
  const uint8_t adv[] = {2, 0x01, 0x06, 5, 0x09, 'T', 'a', 'g', '1'};
  AdvInput in{{0x24, 0x0a, 0xc4, 0x12, 0x34, 0x56}, false, adv, sizeof(adv)};
  DeviceInfo info;
  TEST_ASSERT_TRUE(derive_device(in, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL(int(TrackerNetwork::None), int(info.tracker));
  TEST_ASSERT_FALSE(info.tracker_separated);
}

void test_tracker_eddystone_uid_is_no_tracker() {
  uint8_t data[20] = {0x00, 0xe7};  // UID frame, ranging data, namespace + instance
  for (int i = 2; i < 20; ++i) data[i] = uint8_t(i);
  uint8_t adv[31];
  const size_t len = build_svc_adv(adv, 0xFEAA, data, sizeof(data));
  // Resolvable private address: without a tracker it is only reported on request.
  AdvInput in{{0x70, 0x81, 0x94, 0x0d, 0xfb, 0xab}, true, adv, len};
  DeviceInfo info;
  TEST_ASSERT_FALSE(derive_device(in, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL(int(TrackerNetwork::None), int(info.tracker));
  // A too short 0x40 frame is no Find Hub tracker either.
  const uint8_t shortf[10] = {0x40};
  const size_t len2 = build_svc_adv(adv, 0xFEAA, shortf, sizeof(shortf));
  AdvInput in2{{0x70, 0x81, 0x94, 0x0d, 0xfb, 0xab}, true, adv, len2};
  TEST_ASSERT_FALSE(derive_device(in2, DeriveOptions(), &info));
}

void test_tracker_fmdn() {
  uint8_t data[21] = {0x41};
  std::memset(data + 1, 0x5a, 20);
  uint8_t adv[31];
  size_t len = build_svc_adv(adv, 0xFEAA, data, sizeof(data));
  // Resolvable private address, reported without report_unresolved_rpa.
  AdvInput rpa{{0x70, 0x81, 0x94, 0x0d, 0xfb, 0xab}, true, adv, len};
  DeviceInfo info;
  TEST_ASSERT_TRUE(derive_device(rpa, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL(int(IdKind::Tracker), int(info.kind));
  TEST_ASSERT_EQUAL_STRING("fmdn:7081940dfbab", info.id);
  TEST_ASSERT_EQUAL(int(TrackerNetwork::GoogleFindHub), int(info.tracker));
  TEST_ASSERT_TRUE(info.tracker_separated);
  TEST_ASSERT_EQUAL_HEX8(0x41, info.tracker_info);

  // Frame 0x40 with the hashed flags byte (21 bytes after the frame), non-resolvable address.
  uint8_t normal[22] = {0x40};
  len = build_svc_adv(adv, 0xFEAA, normal, sizeof(normal));
  AdvInput nrpa{{0x30, 0x81, 0x94, 0x0d, 0xfb, 0xab}, true, adv, len};
  TEST_ASSERT_TRUE(derive_device(nrpa, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL_STRING("fmdn:3081940dfbab", info.id);
  TEST_ASSERT_FALSE(info.tracker_separated);
  TEST_ASSERT_EQUAL_HEX8(0x40, info.tracker_info);
}

void test_tracker_dult_near_owner_and_separated() {
  const uint8_t near_owner[] = {0x04, 0x01};  // Amazon, near owner
  uint8_t adv[31];
  size_t len = build_svc_adv(adv, 0xFCB2, near_owner, sizeof(near_owner));
  AdvInput in{{0x50, 0x11, 0x22, 0x33, 0x44, 0x55}, true, adv, len};
  DeviceInfo info;
  TEST_ASSERT_TRUE(derive_device(in, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL_STRING("dult:501122334455", info.id);
  TEST_ASSERT_EQUAL(int(TrackerNetwork::Dult), int(info.tracker));
  TEST_ASSERT_FALSE(info.tracker_separated);
  TEST_ASSERT_EQUAL(4, info.tracker_info);

  const uint8_t separated[] = {0x04, 0x00};
  len = build_svc_adv(adv, 0xFCB2, separated, sizeof(separated));
  in.len = len;
  TEST_ASSERT_TRUE(derive_device(in, DeriveOptions(), &info));
  TEST_ASSERT_TRUE(info.tracker_separated);
}

void test_tracker_dult_yields_to_specific_network() {
  // Find Hub frame plus DULT service data in one advertisement: Find Hub wins.
  uint8_t adv[31];
  size_t n = 0;
  adv[n++] = 0x18; adv[n++] = 0x16; adv[n++] = 0xAA; adv[n++] = 0xFE; adv[n++] = 0x40;
  for (int i = 0; i < 20; ++i) adv[n++] = uint8_t(i);
  adv[n++] = 5; adv[n++] = 0x16; adv[n++] = 0xB2; adv[n++] = 0xFC; adv[n++] = 0x02; adv[n++] = 0x00;
  AdvInput in{{0x50, 0x11, 0x22, 0x33, 0x44, 0x55}, true, adv, n};
  DeviceInfo info;
  TEST_ASSERT_TRUE(derive_device(in, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL_STRING("fmdn:501122334455", info.id);
  TEST_ASSERT_EQUAL(int(TrackerNetwork::GoogleFindHub), int(info.tracker));
  TEST_ASSERT_FALSE(info.tracker_separated);
  TEST_ASSERT_EQUAL_HEX8(0x40, info.tracker_info);
}

void test_tracker_smarttag() {
  const uint8_t data[] = {0x13, 0x22, 0x33};
  uint8_t adv[31];
  const size_t len = build_svc_adv(adv, 0xFD5A, data, sizeof(data));
  AdvInput in{{0x70, 0x81, 0x94, 0x0d, 0xfb, 0xab}, true, adv, len};
  DeviceInfo info;
  TEST_ASSERT_TRUE(derive_device(in, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL_STRING("smarttag:7081940dfbab", info.id);
  TEST_ASSERT_EQUAL(int(TrackerNetwork::Samsung), int(info.tracker));
  TEST_ASSERT_FALSE(info.tracker_separated);
  TEST_ASSERT_EQUAL_HEX8(0x13, info.tracker_info);
}

void test_tracker_tile() {
  // Complete 16-bit UUID list with 0x180F and 0xFEED, static random address: mac id + TILE.
  const uint8_t adv[] = {2, 0x01, 0x06, 5, 0x03, 0x0F, 0x18, 0xED, 0xFE};
  AdvInput stat{{0xe4, 0x11, 0x22, 0x33, 0x44, 0x55}, true, adv, sizeof(adv)};
  DeviceInfo info;
  TEST_ASSERT_TRUE(derive_device(stat, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL(int(IdKind::Mac), int(info.kind));
  TEST_ASSERT_EQUAL_STRING("mac:e41122334455", info.id);
  TEST_ASSERT_EQUAL(int(TrackerNetwork::Tile), int(info.tracker));
  TEST_ASSERT_FALSE(info.tracker_separated);
  TEST_ASSERT_EQUAL(0, info.tracker_info);

  // Service data 0xFEEC with a private address.
  const uint8_t data[] = {0x01, 0x02};
  uint8_t sd[31];
  const size_t len = build_svc_adv(sd, 0xFEEC, data, sizeof(data));
  AdvInput rpa{{0x70, 0x81, 0x94, 0x0d, 0xfb, 0xab}, true, sd, len};
  TEST_ASSERT_TRUE(derive_device(rpa, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL_STRING("tile:7081940dfbab", info.id);
  TEST_ASSERT_EQUAL(int(TrackerNetwork::Tile), int(info.tracker));
}

void test_tracker_irk_wins() {
  uint8_t data[21] = {0x40};
  uint8_t adv[31];
  const size_t len = build_svc_adv(adv, 0xFEAA, data, sizeof(data));
  IrkEntry irk = {};
  std::strcpy(irk.id, "phone1");
  std::memcpy(irk.irk, kSpecIrk, 16);
  DeriveOptions opt;
  opt.irks = &irk;
  opt.irk_count = 1;
  AdvInput in{{0x70, 0x81, 0x94, 0x0d, 0xfb, 0xaa}, true, adv, len};
  DeviceInfo info;
  TEST_ASSERT_TRUE(derive_device(in, opt, &info));
  TEST_ASSERT_EQUAL_STRING("irk:phone1", info.id);
  TEST_ASSERT_EQUAL(int(TrackerNetwork::GoogleFindHub), int(info.tracker));
}

void test_tracker_findmy_separated() {
  uint8_t mfg[27] = {0x12, 0x19, 0x10};
  uint8_t adv[31];
  size_t len = build_mfg_adv(adv, 0x004C, mfg, sizeof(mfg));
  AdvInput in{{0xd1, 0x22, 0x33, 0x44, 0x55, 0x66}, true, adv, len};
  DeviceInfo info;
  TEST_ASSERT_TRUE(derive_device(in, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL_STRING("findmy:d12233445566", info.id);
  TEST_ASSERT_EQUAL(int(TrackerNetwork::AppleFindMy), int(info.tracker));
  TEST_ASSERT_TRUE(info.tracker_separated);
  TEST_ASSERT_EQUAL_HEX8(0x10, info.tracker_info);

  const uint8_t short_form[4] = {0x12, 0x02, 0x24, 0x01};
  len = build_mfg_adv(adv, 0x004C, short_form, sizeof(short_form));
  in.len = len;
  TEST_ASSERT_TRUE(derive_device(in, DeriveOptions(), &info));
  TEST_ASSERT_EQUAL(int(TrackerNetwork::AppleFindMy), int(info.tracker));
  TEST_ASSERT_FALSE(info.tracker_separated);
  TEST_ASSERT_EQUAL_HEX8(0x24, info.tracker_info);
}

// ---------------------------------------------------------------- reliability

void test_retry_schedule() {
  RetrySchedule r;
  r.start(1000);
  TEST_ASSERT_EQUAL(int(RetrySchedule::Action::Wait), int(r.poll(1249)));
  uint32_t t = 1000;
  const uint32_t delays[] = {250, 500, 1000, 2000, 4000};
  for (uint32_t d : delays) {
    t += d;
    TEST_ASSERT_EQUAL(int(RetrySchedule::Action::Wait), int(r.poll(t - 1)));
    TEST_ASSERT_EQUAL(int(RetrySchedule::Action::Resend), int(r.poll(t)));
  }
  TEST_ASSERT_EQUAL(6, r.sends());
  TEST_ASSERT_EQUAL(int(RetrySchedule::Action::Wait), int(r.poll(t + 3999)));
  TEST_ASSERT_EQUAL(int(RetrySchedule::Action::GiveUp), int(r.poll(t + 4000)));
  TEST_ASSERT_FALSE(r.active());
}

void test_retry_schedule_wraps() {
  RetrySchedule r;
  r.start(0xFFFFFF00u);
  TEST_ASSERT_EQUAL(int(RetrySchedule::Action::Wait), int(r.poll(0xFFFFFFF0u)));
  TEST_ASSERT_EQUAL(int(RetrySchedule::Action::Resend), int(r.poll(0x000000FAu)));
}

void test_server_frame_guard() {
  ServerFrameGuard g(0xCAFE);
  TEST_ASSERT_EQUAL(int(ServerFrameGuard::Verdict::Accept), int(g.check(100, 0xCAFE, false)));
  g.commit(100);
  TEST_ASSERT_EQUAL(int(ServerFrameGuard::Verdict::StaleSequence), int(g.check(100, 0xCAFE, false)));
  TEST_ASSERT_EQUAL(int(ServerFrameGuard::Verdict::StaleSequence), int(g.check(99, 0xCAFE, false)));
  TEST_ASSERT_EQUAL(int(ServerFrameGuard::Verdict::WrongSession), int(g.check(101, 0xBEEF, false)));
  TEST_ASSERT_EQUAL(int(ServerFrameGuard::Verdict::Accept), int(g.check(5, 0, true)));
  TEST_ASSERT_EQUAL(int(ServerFrameGuard::Verdict::Accept), int(g.check(101, 0xCAFE, false)));
}

void test_pending_seqs() {
  PendingSeqs p;
  for (uint32_t s = 1; s <= 8; ++s) p.add(s);
  TEST_ASSERT_FALSE(p.contains(1));
  TEST_ASSERT_FALSE(p.contains(2));
  TEST_ASSERT_TRUE(p.contains(3));
  TEST_ASSERT_TRUE(p.contains(8));
  p.clear();
  TEST_ASSERT_FALSE(p.contains(8));
}

void test_device_table() {
  uint32_t h[3], t[3];
  DeviceTable table(h, t, 3);
  TEST_ASSERT_TRUE(table.touch("a", 0));
  TEST_ASSERT_TRUE(table.touch("b", 10));
  TEST_ASSERT_TRUE(table.touch("c", 20));
  TEST_ASSERT_TRUE(table.touch("a", 30));
  TEST_ASSERT_FALSE(table.touch("d", 40));  // evicts "b"
  TEST_ASSERT_EQUAL(3, table.size());
  TEST_ASSERT_EQUAL(2, table.active(50, 25));  // a (30) and d (40)
}

// ---------------------------------------------------------------- batch

void test_batch_limits() {
  MeasurementBatch batch;
  bleloc_v1_Measurement m = bleloc_v1_Measurement_init_zero;
  std::strcpy(m.device_id, "findmy:d12233445566");
  m.rssi = -77;
  m.findmy_status = 0x10;
  m.findmy_key_fragment.size = 22;
  std::memset(m.findmy_key_fragment.bytes, 0x5a, 22);
  std::memset(m.address, 0xd1, 6);
  size_t added = 0;
  while (batch.add(m, 1000 + added)) ++added;
  TEST_ASSERT_TRUE(added > 10);
  TEST_ASSERT_TRUE(added <= MeasurementBatch::kMaxEntries);
  TEST_ASSERT_TRUE(batch.encoded_size() <= kMaxPayloadSize);

  static uint8_t buf[kMaxPayloadSize];
  const size_t n = batch.encode(1100, buf, sizeof(buf));
  TEST_ASSERT_TRUE(n > 0);
  TEST_ASSERT_TRUE(n <= batch.encoded_size());

  static bleloc_v1_Measurements decoded;
  decoded = bleloc_v1_Measurements_init_zero;
  pb_istream_t is = pb_istream_from_buffer(buf, n);
  TEST_ASSERT_TRUE(pb_decode(&is, bleloc_v1_Measurements_fields, &decoded));
  TEST_ASSERT_EQUAL(added, decoded.items_count);
  TEST_ASSERT_EQUAL_UINT32(100, decoded.items[0].age_ms);
  TEST_ASSERT_EQUAL_INT32(-77, decoded.items[0].rssi);
}

void test_batch_entry_limit() {
  MeasurementBatch batch;
  bleloc_v1_Measurement m = bleloc_v1_Measurement_init_zero;
  std::strcpy(m.device_id, "mac:001122334455");
  m.rssi = -60;
  size_t added = 0;
  while (batch.add(m, 0)) ++added;
  TEST_ASSERT_EQUAL(MeasurementBatch::kMaxEntries, added);
  TEST_ASSERT_EQUAL(32, added);
}

void test_hex_parse() {
  uint8_t out[3];
  TEST_ASSERT_TRUE(parse_hex("70:81:94", out, 3));
  TEST_ASSERT_EQUAL_HEX8(0x94, out[2]);
  TEST_ASSERT_FALSE(parse_hex("7081", out, 3));
  TEST_ASSERT_FALSE(parse_hex("70819x", out, 3));
}

void test_pbkdf2_vectors() {
  uint8_t out[32];
  pbkdf2_sha256(reinterpret_cast<const uint8_t*>("passwd"), 6, reinterpret_cast<const uint8_t*>("salt"), 4, 1, out);
  assert_hex("55ac046e56e3089fec1691c22544b605f94185216dde0465e68b9d57c20dacbc", out, 32);
  pbkdf2_sha256(reinterpret_cast<const uint8_t*>("password"), 8, reinterpret_cast<const uint8_t*>("salt"), 4, 4096, out);
  assert_hex("c5e478d59288c841aa530db6845c4c8d962893a001ce4e11a4963873aa98134a", out, 32);
}

void test_form_value() {
  char out[40];
  const char* body = "ssid=My+Net%21&password=&server=host%3A47900&x=a%2";
  TEST_ASSERT_TRUE(form_value(body, "ssid", out, sizeof(out)));
  TEST_ASSERT_EQUAL_STRING("My Net!", out);
  TEST_ASSERT_TRUE(form_value(body, "password", out, sizeof(out)));
  TEST_ASSERT_EQUAL_STRING("", out);
  TEST_ASSERT_TRUE(form_value(body, "server", out, sizeof(out)));
  TEST_ASSERT_EQUAL_STRING("host:47900", out);
  TEST_ASSERT_TRUE(form_value(body, "x", out, sizeof(out)));
  TEST_ASSERT_EQUAL_STRING("a%2", out);
  TEST_ASSERT_FALSE(form_value(body, "ss", out, sizeof(out)));
  TEST_ASSERT_FALSE(form_value(body, "name", out, sizeof(out)));
  char small[4];
  TEST_ASSERT_TRUE(form_value(body, "ssid", small, sizeof(small)));
  TEST_ASSERT_EQUAL_STRING("My ", small);
}

void test_cookie_value() {
  char out[40];
  TEST_ASSERT_TRUE(cookie_value("a=1; bleloc_sid=abc123; z=9", "bleloc_sid", out, sizeof(out)));
  TEST_ASSERT_EQUAL_STRING("abc123", out);
  TEST_ASSERT_TRUE(cookie_value("bleloc_sid=x", "bleloc_sid", out, sizeof(out)));
  TEST_ASSERT_EQUAL_STRING("x", out);
  TEST_ASSERT_FALSE(cookie_value("xbleloc_sid=1", "bleloc_sid", out, sizeof(out)));
}

void test_escaping() {
  TEST_ASSERT_EQUAL_STRING("&lt;a href=&quot;x&quot;&gt;&amp;&#39;", html_escape("<a href=\"x\">&'").c_str());
  TEST_ASSERT_EQUAL_STRING("a\\\\\\\"b\\u000a", json_escape("a\\\"b\n").c_str());
  char s[] = "  host \t";
  trim(s);
  TEST_ASSERT_EQUAL_STRING("host", s);
}

void test_parse_host_port() {
  char host[16];
  uint16_t port = 0;
  TEST_ASSERT_TRUE(parse_host_port("", host, sizeof(host), &port, 47900));
  TEST_ASSERT_EQUAL_STRING("", host);
  TEST_ASSERT_EQUAL(47900, port);
  TEST_ASSERT_TRUE(parse_host_port("ha.local:1234", host, sizeof(host), &port, 47900));
  TEST_ASSERT_EQUAL_STRING("ha.local", host);
  TEST_ASSERT_EQUAL(1234, port);
  TEST_ASSERT_TRUE(parse_host_port("10.0.0.2", host, sizeof(host), &port, 47900));
  TEST_ASSERT_EQUAL(47900, port);
  TEST_ASSERT_FALSE(parse_host_port("host:0", host, sizeof(host), &port, 47900));
  TEST_ASSERT_FALSE(parse_host_port("host:70000", host, sizeof(host), &port, 47900));
  TEST_ASSERT_FALSE(parse_host_port("host:12x", host, sizeof(host), &port, 47900));
  TEST_ASSERT_FALSE(parse_host_port(":12", host, sizeof(host), &port, 47900));
  TEST_ASSERT_FALSE(parse_host_port("bad host", host, sizeof(host), &port, 47900));
  TEST_ASSERT_FALSE(parse_host_port("a-very-long-hostname.example", host, sizeof(host), &port, 47900));
}

void test_improv_wifi_rpc() {
  // [cmd 1, len 10, 4 "Home", 4 "pass", checksum]
  uint8_t pkt[] = {0x01, 0x0A, 0x04, 'H', 'o', 'm', 'e', 0x04, 'p', 'a', 's', 's', 0x00};
  uint32_t sum = 0;
  for (size_t i = 0; i + 1 < sizeof(pkt); ++i) sum += pkt[i];
  pkt[sizeof(pkt) - 1] = uint8_t(sum);
  improv::RpcBuffer buf;
  // Split over two writes like a client with a small MTU.
  TEST_ASSERT_EQUAL(int(improv::RpcBuffer::Result::Incomplete), int(buf.add(pkt, 5)));
  TEST_ASSERT_EQUAL(int(improv::RpcBuffer::Result::Complete), int(buf.add(pkt + 5, sizeof(pkt) - 5)));
  TEST_ASSERT_EQUAL(improv::kWifiSettings, buf.command());
  char ssid[33], pass[65];
  TEST_ASSERT_TRUE(improv::parse_wifi_settings(buf.data(), buf.data_len(), ssid, sizeof(ssid), pass, sizeof(pass)));
  TEST_ASSERT_EQUAL_STRING("Home", ssid);
  TEST_ASSERT_EQUAL_STRING("pass", pass);

  pkt[sizeof(pkt) - 1] ^= 0xFF;
  TEST_ASSERT_EQUAL(int(improv::RpcBuffer::Result::Invalid), int(buf.add(pkt, sizeof(pkt))));
  // Open network: empty password.
  const uint8_t open[] = {0x02, 'A', 'B', 0x00};
  TEST_ASSERT_TRUE(improv::parse_wifi_settings(open, sizeof(open), ssid, sizeof(ssid), pass, sizeof(pass)));
  TEST_ASSERT_EQUAL_STRING("", pass);
  const uint8_t bad[] = {0x05, 'A', 'B', 0x00};
  TEST_ASSERT_FALSE(improv::parse_wifi_settings(bad, sizeof(bad), ssid, sizeof(ssid), pass, sizeof(pass)));
}

void test_improv_result() {
  const char* strings[] = {"BLE-Loc", "0.1.0"};
  uint8_t out[32];
  const size_t n = improv::build_result(improv::kDeviceInfo, strings, 2, out, sizeof(out));
  TEST_ASSERT_EQUAL(2 + 1 + 7 + 1 + 5 + 1, n);
  assert_hex("030e07424c452d4c6f6305302e312e30", out, n - 1);
  uint32_t sum = 0;
  for (size_t i = 0; i + 1 < n; ++i) sum += out[i];
  TEST_ASSERT_EQUAL_HEX8(uint8_t(sum), out[n - 1]);
  const size_t empty = improv::build_result(improv::kWifiSettings, nullptr, 0, out, sizeof(out));
  TEST_ASSERT_EQUAL(3, empty);
  TEST_ASSERT_EQUAL_HEX8(0x01, out[2]);
  TEST_ASSERT_EQUAL(0, improv::build_result(improv::kDeviceInfo, strings, 2, out, 10));
}

int main(int, char**) {
  UNITY_BEGIN();
  RUN_TEST(test_sha256_abc);
  RUN_TEST(test_sha256_two_blocks);
  RUN_TEST(test_hmac_rfc4231_case2);
  RUN_TEST(test_aes128_fips197);
  RUN_TEST(test_ah_spec_vector);
  RUN_TEST(test_irk_resolves_address);
  RUN_TEST(test_reverse_bytes);
  RUN_TEST(test_heartbeat_payload_vector);
  RUN_TEST(test_frame_vector);
  RUN_TEST(test_frame_rejects_tampering);
  RUN_TEST(test_frame_size_limit);
  RUN_TEST(test_config_hash_vector);
  RUN_TEST(test_device_id_ibeacon);
  RUN_TEST(test_device_id_ibeacon_longest_form_fits);
  RUN_TEST(test_device_id_findmy_long_form);
  RUN_TEST(test_device_id_findmy_short_form);
  RUN_TEST(test_device_id_mac_and_tx_power_and_name);
  RUN_TEST(test_device_id_company);
  RUN_TEST(test_device_id_rpa);
  RUN_TEST(test_device_id_malformed_adv);
  RUN_TEST(test_has_prefix);
  RUN_TEST(test_tracker_none_for_plain_device);
  RUN_TEST(test_tracker_eddystone_uid_is_no_tracker);
  RUN_TEST(test_tracker_fmdn);
  RUN_TEST(test_tracker_dult_near_owner_and_separated);
  RUN_TEST(test_tracker_dult_yields_to_specific_network);
  RUN_TEST(test_tracker_smarttag);
  RUN_TEST(test_tracker_tile);
  RUN_TEST(test_tracker_irk_wins);
  RUN_TEST(test_tracker_findmy_separated);
  RUN_TEST(test_retry_schedule);
  RUN_TEST(test_retry_schedule_wraps);
  RUN_TEST(test_server_frame_guard);
  RUN_TEST(test_pending_seqs);
  RUN_TEST(test_device_table);
  RUN_TEST(test_batch_limits);
  RUN_TEST(test_batch_entry_limit);
  RUN_TEST(test_hex_parse);
  RUN_TEST(test_pbkdf2_vectors);
  RUN_TEST(test_form_value);
  RUN_TEST(test_cookie_value);
  RUN_TEST(test_escaping);
  RUN_TEST(test_parse_host_port);
  RUN_TEST(test_improv_wifi_rpc);
  RUN_TEST(test_improv_result);
  return UNITY_END();
}
