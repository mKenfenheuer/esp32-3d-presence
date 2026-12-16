// SPDX-License-Identifier: Apache-2.0
// Web UI on port 80, reachable in the LAN (http://bleloc-xxxxxx.local/) and on
// the fallback hotspot (http://192.168.4.1/). Shows the node status and edits
// WLAN credentials, server address, node key, name and passwords. Once an
// admin password is set, every page needs a login.
#pragma once

#include <cstdint>

#include "config_store.h"

namespace webui {

void start(const Provisioning& prov, const uint8_t node_id[6]);

}  // namespace webui
