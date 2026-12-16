// SPDX-License-Identifier: Apache-2.0
// Development self-test of the web UI over the loopback interface. Off in
// normal builds; enable it with
//   PLATFORMIO_BUILD_FLAGS=-DBLELOC_WEBUI_SELFTEST=1 pio run -e nanoc6 -t upload
// Stage 1 (unprovisioned node) checks the open UI and saves test settings with
// a WLAN that does not exist. Stage 2 (after the restart) checks the login, waits
// for the WPA2 fallback hotspot, then factory-resets the node. The results go to
// the serial log as "SELFTEST PASS/FAIL" lines.
#include "app_config.h"

#if BLELOC_WEBUI_SELFTEST

#include <cstring>
#include <string>

#include "config_store.h"
#include "esp_attr.h"
#include "esp_http_client.h"
#include "esp_log.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"

static const char* TAG = "SELFTEST";

namespace webui_selftest {
namespace {

constexpr const char* kAdmin = "selftest-pass";
constexpr const char* kTestSsid = "BLE-Loc-Selftest-NoSuchNet";

struct Response {
  int status = 0;
  std::string body;
  std::string cookie;
  std::string location;
};

esp_err_t on_event(esp_http_client_event_t* ev) {
  auto* r = static_cast<Response*>(ev->user_data);
  if (ev->event_id == HTTP_EVENT_ON_DATA) {
    r->body.append(static_cast<const char*>(ev->data), ev->data_len);
  } else if (ev->event_id == HTTP_EVENT_ON_HEADER) {
    if (strcasecmp(ev->header_key, "Set-Cookie") == 0) r->cookie = ev->header_value;
    if (strcasecmp(ev->header_key, "Location") == 0) r->location = ev->header_value;
  }
  return ESP_OK;
}

Response request(const char* path, const char* body = nullptr, const char* cookie = nullptr,
                 const char* origin = nullptr) {
  Response r;
  std::string url = std::string("http://127.0.0.1") + path;
  esp_http_client_config_t cfg = {};
  cfg.url = url.c_str();
  cfg.event_handler = on_event;
  cfg.user_data = &r;
  cfg.disable_auto_redirect = true;
  cfg.timeout_ms = 15000;
  cfg.buffer_size = 2048;
  cfg.method = body ? HTTP_METHOD_POST : HTTP_METHOD_GET;
  esp_http_client_handle_t c = esp_http_client_init(&cfg);
  if (body) {
    esp_http_client_set_header(c, "Content-Type", "application/x-www-form-urlencoded");
    esp_http_client_set_post_field(c, body, int(std::strlen(body)));
  }
  if (cookie) esp_http_client_set_header(c, "Cookie", cookie);
  if (origin) esp_http_client_set_header(c, "Origin", origin);
  const esp_err_t err = esp_http_client_perform(c);
  r.status = esp_http_client_get_status_code(c);
  if (err != ESP_OK) ESP_LOGW(TAG, "%s: %s (status %d)", path, esp_err_to_name(err), r.status);
  esp_http_client_cleanup(c);
  return r;
}

int s_failures = 0;
// Survives the software restarts, so the test runs once per power-up.
RTC_NOINIT_ATTR uint32_t s_done_marker;
constexpr uint32_t kDoneMagic = 0x5E1F7E58;

void check(bool ok, const char* what) {
  if (ok) {
    ESP_LOGI(TAG, "PASS %s", what);
  } else {
    ++s_failures;
    ESP_LOGE(TAG, "FAIL %s", what);
  }
}

bool has(const Response& r, const char* text) { return r.body.find(text) != std::string::npos; }

const char* kSettings =
    "ssid=BLE-Loc-Selftest-NoSuchNet&password=12345678&server_host=bleloc-selftest.local&server_port=47901"
    "&key=000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f&name=Selftest%20%3Cnode%3E";

void stage_unprovisioned() {
  Response r = request("/");
  check(r.status == 200 && has(r, "First setup") && has(r, "name=ssid"), "open UI shows the setup form");
  r = request("/api/status");
  check(r.status == 200 && has(r, "\"ap\":{\"active\":true,\"secured\":false"), "status: open hotspot active");
  check(has(r, "\"has_key\":false") && has(r, "\"admin_set\":false"), "status: no key, no admin");
  r = request("/api/scan");
  check(r.status == 200 && has(r, "\"networks\":["), "scan returns a network list");
  ESP_LOGI(TAG, "scan: %s", r.body.substr(0, 300).c_str());
  r = request("/generate_204");
  check(r.status == 404, "unknown URL outside the hotspot gives 404");
  r = request("/settings", "ssid=x", nullptr, "http://evil.example");
  check(r.status == 403, "cross-site POST is rejected");
  // The admin password is optional (BLE-Loc sets it on adoption), so no request here may save
  // valid settings before the end of the stage: saving restarts the node.
  std::string body = std::string(kSettings) + "&admin=" + kAdmin + "&admin2=other-pass";
  r = request("/settings", body.c_str());
  check(r.status == 200 && has(r, "admin passwords differ"), "mismatching admin passwords are rejected");
  r = request("/settings", "ssid=net&password=short&admin=selftest-pass&admin2=selftest-pass");
  check(has(r, "at least 8 characters"), "short WLAN password is rejected");
  r = request("/settings", "ssid=net&server_host=bad%20host&admin=selftest-pass&admin2=selftest-pass");
  check(has(r, "Invalid server host"), "invalid server host is rejected");
  r = request("/settings", "ssid=net&key=1234&admin=selftest-pass&admin2=selftest-pass");
  check(has(r, "64 hex characters"), "short node key is rejected");

  r = request("/api/adopt", "key=1234");
  check(r.status == 400 && has(r, "64 hex"), "adopt rejects a short key");
  r = request("/api/adopt", "key=00", nullptr, "http://evil.example");
  check(r.status == 403, "adopt rejects cross-site posts");
  r = request("/api/adopt", "key=000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f&admin=short");
  check(r.status == 400 && has(r, "8 to 63"), "adopt rejects a short admin password");

  body = std::string(kSettings) + "&admin=" + kAdmin + "&admin2=" + kAdmin;
  r = request("/settings", body.c_str());
  check(r.status == 200 && has(r, "Saved") && has(r, kTestSsid), "valid settings are saved");
  ESP_LOGW(TAG, "stage 1 done, %d failure(s); the node restarts into stage 2", s_failures);
}

void stage_provisioned(const Provisioning& prov) {
  Response r = request("/api/status");
  ESP_LOGI(TAG, "status without login: %d %s", r.status, r.body.c_str());
  check(r.status == 200 && has(r, "\"login_required\":true") && has(r, "\"has_key\":true") && !has(r, "\"ssid\""),
        "status without login shows only the id and the key state");
  r = request("/");
  check(r.status == 200 && has(r, "Admin password") && !has(r, "name=ssid"), "root shows the login page");
  r = request("/settings", "ssid=evil");
  check(r.status == 403, "settings POST without login is rejected");
  r = request("/api/adopt", "key=000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f");
  check(r.status == 403 && has(r, "already adopted"), "adopted node refuses a second adoption");
  r = request("/login", "password=wrong-password");
  check(has(r, "Wrong password") && r.cookie.empty(), "wrong password is rejected");
  r = request("/login", "password=selftest-pass");
  check(r.status == 303 && r.location == "/" && r.cookie.find("bleloc_sid=") == 0, "login sets a session cookie");
  const std::string cookie = r.cookie.substr(0, r.cookie.find(';'));

  r = request("/api/status", nullptr, cookie.c_str());
  check(r.status == 200 && has(r, "\"has_key\":true") && has(r, "\"admin_set\":true"), "status after login");
  check(has(r, "\"name\":\"Selftest <node>\"") && has(r, "\"host\":\"bleloc-selftest.local\"") &&
            has(r, "\"port\":47901"),
        "saved name, host and port");
  check(prov.check_admin_password(kAdmin) && std::strcmp(prov.ap_password, kAdmin) == 0,
        "admin hash matches, hotspot password follows the admin password");
  r = request("/", nullptr, cookie.c_str());
  check(has(r, "Selftest &lt;node&gt;") && has(r, "fingerprint "), "main page escapes the name and shows the key fingerprint");

  ESP_LOGI(TAG, "waiting for the fallback hotspot (WLAN %s does not exist)", kTestSsid);
  bool secured = false;
  for (int i = 0; i < 50 && !secured; ++i) {
    vTaskDelay(pdMS_TO_TICKS(2000));
    r = request("/api/status", nullptr, cookie.c_str());
    secured = has(r, "\"ap\":{\"active\":true,\"secured\":true");
  }
  check(secured, "WPA2 fallback hotspot opens after the uplink stays down");

  r = request("/api/scan", nullptr, cookie.c_str());
  check(r.status == 200 && has(r, "\"networks\":["), "scan with a failing station");
  ESP_LOGI(TAG, "scan: %s", r.body.substr(0, 300).c_str());

  ESP_LOGW(TAG, "hotspot check window: 45 s, then factory reset");
  vTaskDelay(pdMS_TO_TICKS(45000));
  r = request("/factory-reset", "", cookie.c_str());
  check(r.status == 200 && has(r, "erased"), "factory reset from the web UI");
  ESP_LOGW(TAG, "stage 2 done, %d failure(s)", s_failures);
  s_done_marker = kDoneMagic;
}

void task(void*) {
  vTaskDelay(pdMS_TO_TICKS(3000));
  if (s_done_marker == kDoneMagic) {
    ESP_LOGW(TAG, "finished before this restart; power-cycle the node to run it again");
    for (int i = 0; i < 3; ++i) {
      Response r = request("/api/scan");
      check(r.status == 200 && has(r, "\"ssid\""), "scan on the unprovisioned node finds networks");
      vTaskDelay(pdMS_TO_TICKS(3000));
    }
    vTaskDelete(nullptr);
  }
  Provisioning prov;
  const bool loaded = config_store::load_provisioning(&prov);
  if (!loaded || !prov.has_admin) {
    stage_unprovisioned();
  } else if (std::strcmp(prov.ssid, kTestSsid) == 0) {
    stage_provisioned(prov);
  } else {
    ESP_LOGW(TAG, "node has real settings, self-test skipped");
  }
  vTaskDelete(nullptr);
}

}  // namespace

void start() { xTaskCreate(task, "selftest", 8192, nullptr, 2, nullptr); }

}  // namespace webui_selftest

#endif
