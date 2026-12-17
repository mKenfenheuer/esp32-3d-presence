// Copied by esphome/sync_sources.py from firmware/lib/bleloc_core/src/web_util.cpp. Do not edit here.
// SPDX-License-Identifier: Apache-2.0
#include "web_util.h"

#include <cctype>
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace bleloc {

namespace {
int hex_digit(char c) {
  if (c >= '0' && c <= '9') return c - '0';
  if (c >= 'a' && c <= 'f') return c - 'a' + 10;
  if (c >= 'A' && c <= 'F') return c - 'A' + 10;
  return -1;
}
}  // namespace

void url_decode(const char* in, size_t len, char* out, size_t cap) {
  if (cap == 0) return;
  size_t o = 0;
  for (size_t i = 0; i < len && o + 1 < cap; ++i) {
    if (in[i] == '+') {
      out[o++] = ' ';
    } else if (in[i] == '%' && i + 2 < len && hex_digit(in[i + 1]) >= 0 && hex_digit(in[i + 2]) >= 0) {
      out[o++] = char(hex_digit(in[i + 1]) * 16 + hex_digit(in[i + 2]));
      i += 2;
    } else {
      out[o++] = in[i];
    }
  }
  out[o] = 0;
}

bool form_value(const char* body, const char* key, char* out, size_t cap) {
  const size_t klen = std::strlen(key);
  const char* p = body;
  while (p && *p) {
    const char* end = std::strchr(p, '&');
    const size_t len = end ? size_t(end - p) : std::strlen(p);
    if (len >= klen + 1 && p[klen] == '=' && std::strncmp(p, key, klen) == 0) {
      url_decode(p + klen + 1, len - klen - 1, out, cap);
      return true;
    }
    p = end ? end + 1 : nullptr;
  }
  if (cap) out[0] = 0;
  return false;
}

bool cookie_value(const char* header, const char* name, char* out, size_t cap) {
  const size_t nlen = std::strlen(name);
  const char* p = header;
  while (p && *p) {
    while (*p == ' ' || *p == ';') ++p;
    const char* end = std::strchr(p, ';');
    const size_t len = end ? size_t(end - p) : std::strlen(p);
    if (len >= nlen + 1 && p[nlen] == '=' && std::strncmp(p, name, nlen) == 0) {
      size_t vlen = len - nlen - 1;
      if (vlen >= cap) vlen = cap ? cap - 1 : 0;
      if (cap) {
        std::memcpy(out, p + nlen + 1, vlen);
        out[vlen] = 0;
      }
      return true;
    }
    p = end;
  }
  if (cap) out[0] = 0;
  return false;
}

void trim(char* s) {
  size_t n = std::strlen(s);
  while (n > 0 && std::isspace(uint8_t(s[n - 1]))) s[--n] = 0;
  size_t start = 0;
  while (s[start] && std::isspace(uint8_t(s[start]))) ++start;
  if (start) std::memmove(s, s + start, n - start + 1);
}

std::string html_escape(const char* in) {
  std::string out;
  for (const char* p = in; *p; ++p) {
    switch (*p) {
      case '&': out += "&amp;"; break;
      case '<': out += "&lt;"; break;
      case '>': out += "&gt;"; break;
      case '"': out += "&quot;"; break;
      case '\'': out += "&#39;"; break;
      default: out += *p;
    }
  }
  return out;
}

std::string json_escape(const char* in) {
  std::string out;
  for (const char* p = in; *p; ++p) {
    const uint8_t c = uint8_t(*p);
    if (c == '"' || c == '\\') {
      out += '\\';
      out += char(c);
    } else if (c < 0x20) {
      char buf[8];
      std::snprintf(buf, sizeof(buf), "\\u%04x", c);
      out += buf;
    } else {
      out += char(c);
    }
  }
  return out;
}

bool parse_host_port(const char* text, char* host, size_t host_cap, uint16_t* port, uint16_t default_port) {
  *port = default_port;
  if (host_cap) host[0] = 0;
  const char* colon = std::strrchr(text, ':');
  size_t host_len = colon ? size_t(colon - text) : std::strlen(text);
  if (colon) {
    char* end = nullptr;
    const long p = std::strtol(colon + 1, &end, 10);
    if (end == colon + 1 || *end != 0 || p < 1 || p > 65535) return false;
    *port = uint16_t(p);
    if (host_len == 0) return false;
  }
  if (host_len >= host_cap) return false;
  for (size_t i = 0; i < host_len; ++i) {
    const char c = text[i];
    if (!(std::isalnum(uint8_t(c)) || c == '.' || c == '-' || c == '_')) return false;
  }
  std::memcpy(host, text, host_len);
  host[host_len] = 0;
  return true;
}

}  // namespace bleloc
