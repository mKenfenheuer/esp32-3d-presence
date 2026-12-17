// SPDX-License-Identifier: Apache-2.0
// UDP link to the server: discovery, sessions, measurements, heartbeats,
// configuration and commands (docs/protocol.md).
#pragma once

#include <cstdint>

#include "config_store.h"
#include "freertos/FreeRTOS.h"
#include "freertos/queue.h"

namespace transport {

// Starts the transport task. Takes ownership of nothing; prov is copied.
void start(const Provisioning& prov, const uint8_t node_id[6], uint32_t boot_count,
           QueueHandle_t measurements);

struct Status {
  bool started = false;
  const char* state = "stopped";  // resolving, hello, connected, backoff
  uint8_t server_ip[4] = {0};
  uint16_t server_port = 0;
  uint32_t last_rx_age_ms = 0;    // 0: nothing received yet
  uint32_t frames_sent = 0;
  uint32_t boot_count = 0;
};
// Snapshot for the web UI; fields may be a few milliseconds apart.
Status status();

// Thread-safe: reports an enrolled IRK to the server (ENROLLED frame).
void notify_enrolled(const uint8_t irk[16], const uint8_t address[6]);
/// Reports a failed pairing as central to the server (Enrolled.error).
void notify_pair_failed(const char* error);

}  // namespace transport
