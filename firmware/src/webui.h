// SPDX-License-Identifier: Apache-2.0
// Web UI on port 80, reachable in the LAN (http://bleloc-xxxxxx.local/) and on
// the fallback hotspot (http://192.168.4.1/). Shows the node status and edits
// WLAN credentials, server address, node key, name and passwords. Once an
// admin password is set, every page needs a login.
//
// Adoption: a node without node key and admin password accepts
// POST /api/adopt (key, server_host, server_port, name, admin) from Home
// Assistant, which finds it via mDNS as _bleloc-node._tcp with TXT adopted=0.
#pragma once

#include <cstdint>

#include "config_store.h"

namespace webui {

void start(const Provisioning& prov, const uint8_t node_id[6]);
// Re-reads the provisioning from NVS (after Improv stored WLAN credentials).
void reload();

}  // namespace webui
