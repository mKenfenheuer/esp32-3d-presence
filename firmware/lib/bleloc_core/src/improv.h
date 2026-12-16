// SPDX-License-Identifier: Apache-2.0
// Improv Wi-Fi over BLE (https://www.improv-wifi.com/ble/): packet framing.
// The Home Assistant Companion app and the improv_ble integration use it to
// hand Wi-Fi credentials to a new node.
#pragma once

#include <cstddef>
#include <cstdint>

namespace bleloc::improv {

enum class State : uint8_t { AuthorizationRequired = 1, Authorized = 2, Provisioning = 3, Provisioned = 4 };

enum class Error : uint8_t {
  None = 0,
  InvalidRpc = 1,
  UnknownRpc = 2,
  UnableToConnect = 3,
  NotAuthorized = 4,
  Unknown = 0xFF,
};

enum Command : uint8_t { kWifiSettings = 1, kIdentify = 2, kDeviceInfo = 3, kScanNetworks = 4 };

constexpr uint8_t kCapabilityIdentify = 0x01;

// Collects RPC writes: [command, length, data..., checksum]. A client may split
// one packet over several writes.
class RpcBuffer {
 public:
  enum class Result { Incomplete, Complete, Invalid };

  Result add(const uint8_t* data, size_t len);
  void reset() { len_ = 0; }
  uint8_t command() const { return buf_[0]; }
  const uint8_t* data() const { return buf_ + 2; }
  size_t data_len() const { return buf_[1]; }

 private:
  uint8_t buf_[2 + 255 + 1] = {};
  size_t len_ = 0;
};

// Parses the data of kWifiSettings: [ssid length, ssid, password length, password].
bool parse_wifi_settings(const uint8_t* data, size_t len, char* ssid, size_t ssid_cap, char* password,
                         size_t password_cap);

// Builds an RPC result: [command, length, (string length, string)..., checksum].
// Returns the packet size, 0 if it does not fit into cap.
size_t build_result(uint8_t command, const char* const* strings, size_t count, uint8_t* out, size_t cap);

// Service data for UUID 0x4677 in the advertisement: state, capabilities, 4 reserved bytes.
void service_data(State state, uint8_t capabilities, uint8_t out[6]);

}  // namespace bleloc::improv
