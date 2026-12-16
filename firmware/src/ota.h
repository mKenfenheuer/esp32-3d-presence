// SPDX-License-Identifier: Apache-2.0
// Firmware update from the server. The SHA-256 of the downloaded image must
// match before the node switches the boot partition.
#pragma once

#include <cstdint>

namespace ota {

enum class StartResult { Started, Busy, Invalid };

StartResult start(const char* url, const uint8_t sha256[32]);
bool running();
// Progress of a running update or the reason the last one failed; empty if there is nothing to say.
// After a rollback it names the version that did not start.
const char* status();

// Confirms a freshly updated image after the first successful server session.
void mark_valid();
// True while a new image waits for confirmation (rollback pending).
bool pending_verify();
// Rolls back to the previous image. Does not return.
void rollback();

}  // namespace ota
