// SPDX-License-Identifier: Apache-2.0
// BLE-Loc node as an ESPHome component: reports BLE advertisements to a BLE-Loc
// server over the signed UDP protocol (docs/protocol.md), next to whatever else
// the ESPHome device does. Scanning stays with esp32_ble_tracker, so the
// component coexists with bluetooth_proxy and other BLE listeners.
#pragma once

#include <array>
#include <atomic>
#include <cstdint>
#include <mutex>
#include <string>

#include "esphome/components/esp32_ble_tracker/esp32_ble_tracker.h"
#include "esphome/core/automation.h"
#include "esphome/core/component.h"
#include "esphome/core/preferences.h"

#include "batch.h"
#include "bleloc.pb.h"
#include "device_id.h"
#include "frame.h"
#include "reliability.h"

#ifdef USE_MDNS
#include <mdns.h>
#endif

#include <lwip/sockets.h>

namespace esphome::bleloc_esphome {

class BleLocHttpHandler;

class BleLocNode : public Component, public esp32_ble_tracker::ESPBTDeviceListener {
 public:
  static constexpr size_t kMaxDevices = 100;
  static constexpr size_t kMaxIrks = sizeof(bleloc_v1_Config::irks) / sizeof(bleloc_v1_KnownIrk);
  static constexpr size_t kMaxIgnore =
      sizeof(bleloc_v1_Config::ignore_prefixes) / sizeof(bleloc_v1_Config::ignore_prefixes[0]);

  BleLocNode();

  void setup() override;
  void loop() override;
  void dump_config() override;
  float get_setup_priority() const override { return setup_priority::AFTER_WIFI; }

  bool parse_device(const esp32_ble_tracker::ESPBTDevice &device) override;

  // Configuration from YAML.
  void set_fixed_key(const std::array<uint8_t, 32> &key);
  void set_server(const char *host, uint16_t port);
  void set_node_name(const char *name);
  void set_adoption(bool enabled) { this->adoption_enabled_ = enabled; }
  void set_http_port(uint16_t port) { this->http_port_ = port; }
  Trigger<uint32_t> *get_identify_trigger() { return &this->identify_trigger_; }
  void set_has_identify(bool value) { this->has_identify_ = value; }

  /// Forgets the key an adoption stored, so BLE-Loc can adopt the node again.
  void reset();

  // HTTP adoption API, called from the web server task.
  std::string status_json();
  /// Returns an HTTP status code; error is set unless the code is 200.
  int adopt(const std::string &key, const std::string &host, const std::string &port, const std::string &name,
            std::string *error);

 protected:
  enum class State : uint8_t { WaitNetwork, Resolving, Hello, Connected, Backoff };

  // A node -> server frame that waits for an acknowledgement.
  struct Pending {
    bool used{false};
    ::bleloc::FrameType type{::bleloc::FrameType::Hello};
    uint8_t payload[200];
    size_t len{0};
    ::bleloc::RetrySchedule retry;
    ::bleloc::PendingSeqs seqs;
  };

  // Settings from the last Config of the server.
  struct Settings {
    int min_rssi{-100};
    uint32_t flush_interval_ms{50};
    uint32_t heartbeat_interval_s{10};
    bool report_unresolved_rpa{false};
    bool report_names{false};
    ::bleloc::IrkEntry irks[kMaxIrks]{};
    size_t irk_count{0};
    uint32_t forget_ms{150000};
    char ignore_prefixes[kMaxIgnore][17]{};
    size_t ignore_count{0};
    uint32_t config_hash{0};
  };

  // Persisted in flash: what an adoption handed over.
  struct Provisioning {
    uint8_t version;
    uint8_t has_key;
    uint8_t key[32];
    char host[64];
    uint16_t port;
    char name[33];
  } __attribute__((packed));

  struct AdoptRequest {
    bool pending{false};
    uint8_t key[32];
    char host[64];
    uint16_t port;
    char name[33];
  };

  bool has_key_() const { return this->has_key_flag_.load(); }
  void apply_adoption_();
  void announce_();
  void restart_link_();

  bool open_socket_();
  void close_socket_();
  bool start_resolve_();
  bool poll_resolve_();

  uint32_t send_frame_(::bleloc::FrameType type, const uint8_t *payload, size_t len);
  void start_pending_(Pending &p, ::bleloc::FrameType type, const uint8_t *payload, size_t len);
  void service_pending_(Pending &p, uint32_t now);
  void start_hello_(uint32_t challenge);
  void send_heartbeat_();
  void send_ack_(uint32_t acked_seq, bleloc_v1_Ack_Result result, const char *message);
  void flush_();

  void receive_all_();
  void handle_config_(const ::bleloc::FrameHeader &h, const uint8_t *payload, size_t len);
  void handle_command_(const ::bleloc::FrameHeader &h, const uint8_t *payload, size_t len);
  void handle_ack_(const ::bleloc::FrameHeader &h, const uint8_t *payload, size_t len);
  void session_confirmed_();
  void enter_backoff_();

  const char *node_name_() const;
#ifdef USE_MDNS
  bool search_running_() const { return this->search_ != nullptr; }
#else
  bool search_running_() const { return false; }
#endif

  // Identity and keys.
  uint8_t node_id_[6]{};
  char node_id_hex_[13]{};
  bool fixed_key_{false};
  uint8_t key_[32]{};
  std::atomic<bool> has_key_flag_{false};
  std::string yaml_host_;
  uint16_t yaml_port_{::bleloc::kDefaultPort};
  std::string yaml_name_;
  Provisioning prov_{};
  ESPPreferenceObject prov_pref_;
  uint32_t boot_count_{0};
  bool adoption_enabled_{true};
  uint16_t http_port_{80};
  BleLocHttpHandler *http_handler_{nullptr};
  std::mutex adopt_lock_;
  AdoptRequest adopt_request_;
  bool announced_{false};
  bool announced_adopted_{false};

  // Link to the server.
  State state_{State::WaitNetwork};
  int sock_{-1};
  sockaddr_in server_{};
  uint32_t session_{0};
  uint32_t seq_{0};
  ::bleloc::ServerFrameGuard guard_;
  Pending hello_;
  uint32_t backoff_ms_{2000};
  uint32_t backoff_until_{0};
  uint32_t next_heartbeat_{0};
  uint32_t last_server_rx_{0};
  uint32_t frames_sent_{0};
  uint32_t adverts_seen_{0};
  uint32_t dropped_{0};
  bool logged_server_{false};
#ifdef USE_MDNS
  mdns_search_once_t *search_{nullptr};
#endif

  Settings settings_;
  ::bleloc::MeasurementBatch batch_;
  uint32_t table_hashes_[kMaxDevices]{};
  uint32_t table_seen_[kMaxDevices]{};
  ::bleloc::DeviceTable table_;

  uint8_t tx_[::bleloc::kMaxFrameSize]{};
  uint8_t rx_[::bleloc::kMaxFrameSize + 64]{};
  uint8_t payload_[::bleloc::kMaxPayloadSize]{};
  bleloc_v1_Config config_msg_{};

  Trigger<uint32_t> identify_trigger_;
  bool has_identify_{false};
};

template<typename... Ts> class ResetAction : public Action<Ts...>, public Parented<BleLocNode> {
 public:
  void play(const Ts &...x) override { this->parent_->reset(); }
};

}  // namespace esphome::bleloc_esphome
