// SPDX-License-Identifier: Apache-2.0
// TRACKER_SOUND: connects to a location tracker as central, without pairing,
// and asks it to play its sound (DULT non-owner service, AirTag, Find My
// accessory). The result goes to the server as Heartbeat.action_status.
#pragma once

#include <cstddef>
#include <cstdint>

namespace tracker_sound {

enum class StartResult { Started, Busy, Invalid };

// Creates the timers. Call once before the host starts.
void init();
// address is MSB first and must be 6 bytes; address_type 0 public, 1 random;
// tracker is the TrackerNetwork value and decides which service is tried first.
StartResult start(const uint8_t* address, size_t address_len, uint8_t address_type, uint8_t tracker);
bool active();

// Last result, "sound <12 hex address> <state>", empty before the first command.
void status(char* out, size_t cap);
// True once after the status changed; the transport then sends a heartbeat at once.
bool take_changed();

}  // namespace tracker_sound
