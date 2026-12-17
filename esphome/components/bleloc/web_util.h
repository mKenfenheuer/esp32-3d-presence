// Copied by esphome/sync_sources.py from firmware/lib/bleloc_core/src/web_util.h. Do not edit here.
// SPDX-License-Identifier: Apache-2.0
// Small helpers for the node's web UI: form parsing and output escaping.
#pragma once

#include <cstddef>
#include <cstdint>
#include <string>

namespace bleloc {

// Decodes application/x-www-form-urlencoded text ('+' and %XX). Truncates to cap-1 bytes.
void url_decode(const char* in, size_t len, char* out, size_t cap);
// Finds key in a form body and decodes its value. Returns false (and an empty out) if missing.
bool form_value(const char* body, const char* key, char* out, size_t cap);
// Finds a cookie in a Cookie header value. Returns false (and an empty out) if missing.
bool cookie_value(const char* header, const char* name, char* out, size_t cap);
// Removes leading and trailing whitespace in place.
void trim(char* s);

std::string html_escape(const char* in);
// Escapes for a JSON string literal (without the quotes).
std::string json_escape(const char* in);

// Parses "host", "host:port" or "" (automatic). Returns false for an invalid port or a
// host longer than host_cap-1. port keeps default_port when the text has none.
bool parse_host_port(const char* text, char* host, size_t host_cap, uint16_t* port, uint16_t default_port);

}  // namespace bleloc
