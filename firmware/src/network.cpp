// SPDX-License-Identifier: Apache-2.0
#include "network.h"

#include <algorithm>
#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <cstring>

#include "app_config.h"
#include "esp_event.h"
#include "esp_log.h"
#include "esp_netif.h"
#include "esp_wifi.h"
#include "freertos/event_groups.h"
#include "freertos/task.h"
#include "led.h"
#include "lwip/sockets.h"
#include "mdns.h"
#include "reliability.h"
#include "util.h"

#if BLELOC_ETHERNET
#include "driver/gpio.h"
#include "esp_eth.h"
#endif

static const char* TAG = "network";

namespace network {
namespace {

constexpr EventBits_t kUpBit = BIT0;
// While a client uses the hotspot, the station retries only this often: every
// attempt scans all channels and briefly takes the hotspot off its channel.
constexpr uint32_t kApClientRetryMs = 60 * 1000;
constexpr uint32_t kConnectTimeoutMs = 30 * 1000;

EventGroupHandle_t s_events = nullptr;
esp_netif_t* s_netif = nullptr;  // uplink: WLAN station or Ethernet
esp_netif_t* s_ap_netif = nullptr;
std::atomic<bool> s_ever_up{false};
std::atomic<uint32_t> s_up_since_ms{0};
char s_hostname[24];
char s_ap_ssid[33];
char s_ap_password[64];
std::atomic<bool> s_uplink_configured{false};

std::atomic<bool> s_ap_active{false};
bool s_dns_started = false;
uint32_t s_last_up_ms = 0;
uint32_t s_last_client_ms = 0;

#if !BLELOC_ETHERNET
char s_ssid[33];
std::atomic<bool> s_sta_started{false};
std::atomic<bool> s_connected{false};
std::atomic<bool> s_connecting{false};
std::atomic<bool> s_scanning{false};
std::atomic<uint32_t> s_next_connect_ms{0};
std::atomic<uint8_t> s_last_reason{0};
uint32_t s_connect_started_ms = 0;
uint32_t s_backoff_ms = 1000;
#endif

void on_ip(void*, esp_event_base_t, int32_t id, void* data) {
  if (id == IP_EVENT_STA_GOT_IP || id == IP_EVENT_ETH_GOT_IP) {
    auto* ev = static_cast<ip_event_got_ip_t*>(data);
    ESP_LOGI(TAG, "got IP " IPSTR ", web UI at http://%s.local/", IP2STR(&ev->ip_info.ip), s_hostname);
    s_ever_up = true;
    s_up_since_ms = now_ms();
    xEventGroupSetBits(s_events, kUpBit);
  } else if (id == IP_EVENT_STA_LOST_IP || id == IP_EVENT_ETH_LOST_IP) {
    ESP_LOGW(TAG, "lost IP");
    xEventGroupClearBits(s_events, kUpBit);
  }
}

uint8_t ap_client_count() {
  if (!s_ap_active) return 0;
  wifi_sta_list_t list;
  if (esp_wifi_ap_get_sta_list(&list) != ESP_OK) return 0;
  return uint8_t(list.num);
}

// ---------------------------------------------------------------- captive DNS

// Answers every A query on the hotspot with the node's address so that phones
// show the setup page. Silent while the hotspot is off.
void dns_task(void*) {
  const int sock = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
  sockaddr_in addr = {};
  addr.sin_family = AF_INET;
  addr.sin_port = htons(53);
  addr.sin_addr.s_addr = htonl(INADDR_ANY);
  if (sock < 0 || bind(sock, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) != 0) {
    ESP_LOGE(TAG, "DNS socket failed");
    vTaskDelete(nullptr);
  }
  uint8_t buf[512];
  for (;;) {
    sockaddr_in from = {};
    socklen_t flen = sizeof(from);
    const int n = recvfrom(sock, buf, sizeof(buf) - 16, 0, reinterpret_cast<sockaddr*>(&from), &flen);
    if (!s_ap_active || n < 12 || (buf[2] & 0x80)) continue;  // hotspot off, too short or a response
    esp_netif_ip_info_t ap_ip;
    if (esp_netif_get_ip_info(s_ap_netif, &ap_ip) != ESP_OK) continue;
    // Only clients of the hotspot get the redirect.
    if ((from.sin_addr.s_addr & ap_ip.netmask.addr) != (ap_ip.ip.addr & ap_ip.netmask.addr)) continue;
    const uint16_t qdcount = uint16_t((buf[4] << 8) | buf[5]);
    if (qdcount < 1) continue;
    size_t i = 12;
    while (i < size_t(n) && buf[i] != 0) i += buf[i] + 1;  // skip QNAME labels
    if (i + 5 > size_t(n)) continue;
    const uint16_t qtype = uint16_t((buf[i + 1] << 8) | buf[i + 2]);
    const size_t qend = i + 5;
    buf[2] = 0x81;  // response, recursion desired
    buf[3] = 0x80;  // recursion available, no error
    buf[4] = 0;
    buf[5] = 1;  // one question
    buf[8] = buf[9] = buf[10] = buf[11] = 0;
    size_t len = qend;
    if (qtype == 1) {
      buf[6] = 0;
      buf[7] = 1;
      uint8_t answer[16] = {0xC0, 0x0C, 0, 1, 0, 1, 0, 0, 0, 30, 0, 4, 0, 0, 0, 0};
      std::memcpy(answer + 12, &ap_ip.ip.addr, 4);
      std::memcpy(buf + len, answer, sizeof(answer));
      len += sizeof(answer);
    } else {
      buf[6] = 0;
      buf[7] = 0;
    }
    sendto(sock, buf, len, 0, reinterpret_cast<sockaddr*>(&from), flen);
  }
}

// ---------------------------------------------------------------- hotspot

void configure_ap() {
  wifi_config_t ap = {};
  copy_str(reinterpret_cast<char*>(ap.ap.ssid), sizeof(ap.ap.ssid), s_ap_ssid);
  ap.ap.ssid_len = uint8_t(std::strlen(s_ap_ssid));
  ap.ap.channel = 1;  // follows the station's channel while that one is connected
  ap.ap.max_connection = 4;
  if (std::strlen(s_ap_password) >= 8) {
    copy_str(reinterpret_cast<char*>(ap.ap.password), sizeof(ap.ap.password), s_ap_password);
    ap.ap.authmode = WIFI_AUTH_WPA2_PSK;
  } else {
    ap.ap.authmode = WIFI_AUTH_OPEN;
  }
  ESP_ERROR_CHECK(esp_wifi_set_config(WIFI_IF_AP, &ap));
}

void set_ap(bool on, uint32_t now) {
#if BLELOC_ETHERNET
  if (on) {
    ESP_ERROR_CHECK(esp_wifi_set_mode(WIFI_MODE_AP));
    configure_ap();
    ESP_ERROR_CHECK(esp_wifi_start());
  } else {
    esp_wifi_stop();
  }
#else
  ESP_ERROR_CHECK(esp_wifi_set_mode(on ? WIFI_MODE_APSTA : WIFI_MODE_STA));
  if (on) configure_ap();
#endif
  s_ap_active = on;
  s_last_client_ms = now;
  led::set_portal(on);
  if (on) {
    ESP_LOGW(TAG, "hotspot \"%s\" open (%s): http://192.168.4.1/", s_ap_ssid,
             std::strlen(s_ap_password) >= 8 ? "WPA2" : "no password");
    if (!s_dns_started) {
      s_dns_started = true;
      xTaskCreate(dns_task, "dns", 3072, nullptr, 4, nullptr);
    }
  } else {
    ESP_LOGI(TAG, "hotspot closed");
  }
}

// ---------------------------------------------------------------- WLAN station

#if !BLELOC_ETHERNET
void on_wifi(void*, esp_event_base_t, int32_t id, void* data) {
  switch (id) {
    case WIFI_EVENT_STA_START:
      s_sta_started = true;
      break;
    case WIFI_EVENT_STA_CONNECTED:
      s_connecting = false;
      s_connected = true;
      s_backoff_ms = 1000;
      s_last_reason = 0;
      break;
    case WIFI_EVENT_STA_DISCONNECTED: {
      auto* ev = static_cast<wifi_event_sta_disconnected_t*>(data);
      if (s_connected || ev->reason != s_last_reason)
        ESP_LOGW(TAG, "WLAN \"%s\" disconnected (reason %d), retry in %lu ms", s_ssid, ev->reason,
                 static_cast<unsigned long>(s_backoff_ms));
      s_last_reason = ev->reason;
      s_connected = false;
      s_connecting = false;
      xEventGroupClearBits(s_events, kUpBit);
      s_next_connect_ms = now_ms() + s_backoff_ms;
      s_backoff_ms = s_backoff_ms * 2 > 30000 ? 30000 : s_backoff_ms * 2;
      break;
    }
    case WIFI_EVENT_AP_STACONNECTED:
      ESP_LOGI(TAG, "hotspot client connected");
      break;
    case WIFI_EVENT_AP_STADISCONNECTED:
      ESP_LOGI(TAG, "hotspot client left");
      break;
    default:
      break;
  }
}

void configure_sta(const char* ssid, const char* password) {
  copy_str(s_ssid, sizeof(s_ssid), ssid);
  wifi_config_t wc = {};
  copy_str(reinterpret_cast<char*>(wc.sta.ssid), sizeof(wc.sta.ssid), ssid);
  copy_str(reinterpret_cast<char*>(wc.sta.password), sizeof(wc.sta.password), password);
  wc.sta.threshold.authmode = password[0] ? WIFI_AUTH_WPA2_PSK : WIFI_AUTH_OPEN;
  wc.sta.scan_method = WIFI_ALL_CHANNEL_SCAN;  // pick the strongest AP of a multi-AP network
  wc.sta.sort_method = WIFI_CONNECT_AP_BY_SIGNAL;
  wc.sta.pmf_cfg.capable = true;
  ESP_ERROR_CHECK(esp_wifi_set_config(WIFI_IF_STA, &wc));
}

void maybe_connect(uint32_t now, uint8_t ap_clients) {
  if (s_connecting && now - s_connect_started_ms > kConnectTimeoutMs) s_connecting = false;
  if (!s_uplink_configured || !s_sta_started || s_connected || s_connecting || s_scanning) return;
  if (!bleloc::time_reached(now, s_next_connect_ms)) return;
  if (ap_clients > 0 && now - s_connect_started_ms < kApClientRetryMs) return;
  s_connecting = true;
  s_connect_started_ms = now;
  const esp_err_t err = esp_wifi_connect();
  if (err != ESP_OK) {
    ESP_LOGW(TAG, "connect: %s", esp_err_to_name(err));
    s_connecting = false;
    s_next_connect_ms = now + 5000;
  }
}

esp_err_t start_wifi(const Provisioning& prov) {
  s_netif = esp_netif_create_default_wifi_sta();
  esp_netif_set_hostname(s_netif, s_hostname);
  s_ap_netif = esp_netif_create_default_wifi_ap();
  wifi_init_config_t init = WIFI_INIT_CONFIG_DEFAULT();
  ESP_ERROR_CHECK(esp_wifi_init(&init));
  ESP_ERROR_CHECK(esp_wifi_set_storage(WIFI_STORAGE_RAM));
  ESP_ERROR_CHECK(esp_event_handler_register(WIFI_EVENT, ESP_EVENT_ANY_ID, on_wifi, nullptr));

  ESP_ERROR_CHECK(esp_wifi_set_mode(WIFI_MODE_STA));
  configure_sta(prov.ssid, prov.password);
  if (!s_uplink_configured) set_ap(true, now_ms());
  // Modem sleep is required while Bluetooth is active (coexistence).
  ESP_ERROR_CHECK(esp_wifi_start());
  if (s_uplink_configured) ESP_LOGI(TAG, "connecting to \"%s\"", prov.ssid);
  return ESP_OK;
}
#else
// Olimex ESP32-POE: LAN8720 PHY, RMII clock output on GPIO17, PHY power on GPIO12.
constexpr gpio_num_t kPhyPower = GPIO_NUM_12;

void on_eth(void*, esp_event_base_t, int32_t id, void*) {
  if (id == ETHERNET_EVENT_CONNECTED) ESP_LOGI(TAG, "Ethernet link up");
  if (id == ETHERNET_EVENT_DISCONNECTED) {
    ESP_LOGW(TAG, "Ethernet link down");
    xEventGroupClearBits(s_events, kUpBit);
  }
}

esp_err_t start_ethernet() {
  gpio_config_t io = {};
  io.pin_bit_mask = 1ULL << kPhyPower;
  io.mode = GPIO_MODE_OUTPUT;
  gpio_config(&io);
  gpio_set_level(kPhyPower, 1);
  vTaskDelay(pdMS_TO_TICKS(10));

  eth_mac_config_t mac_config = ETH_MAC_DEFAULT_CONFIG();
  eth_esp32_emac_config_t emac = ETH_ESP32_EMAC_DEFAULT_CONFIG();
  emac.smi_gpio.mdc_num = 23;
  emac.smi_gpio.mdio_num = 18;
  emac.clock_config.rmii.clock_mode = EMAC_CLK_OUT;
  emac.clock_config.rmii.clock_gpio = EMAC_CLK_OUT_180_GPIO;
  esp_eth_mac_t* mac = esp_eth_mac_new_esp32(&emac, &mac_config);

  eth_phy_config_t phy_config = ETH_PHY_DEFAULT_CONFIG();
  phy_config.phy_addr = 0;
  phy_config.reset_gpio_num = -1;
  esp_eth_phy_t* phy = esp_eth_phy_new_lan87xx(&phy_config);

  esp_eth_config_t config = ETH_DEFAULT_CONFIG(mac, phy);
  esp_eth_handle_t handle = nullptr;
  ESP_ERROR_CHECK(esp_eth_driver_install(&config, &handle));

  esp_netif_config_t ncfg = ESP_NETIF_DEFAULT_ETH();
  s_netif = esp_netif_new(&ncfg);
  esp_netif_set_hostname(s_netif, s_hostname);
  ESP_ERROR_CHECK(esp_netif_attach(s_netif, esp_eth_new_netif_glue(handle)));
  ESP_ERROR_CHECK(esp_event_handler_register(ETH_EVENT, ESP_EVENT_ANY_ID, on_eth, nullptr));

  // The radio only serves the fallback hotspot.
  s_ap_netif = esp_netif_create_default_wifi_ap();
  wifi_init_config_t init = WIFI_INIT_CONFIG_DEFAULT();
  ESP_ERROR_CHECK(esp_wifi_init(&init));
  ESP_ERROR_CHECK(esp_wifi_set_storage(WIFI_STORAGE_RAM));
  if (!s_uplink_configured) set_ap(true, now_ms());
  return esp_eth_start(handle);
}
#endif

// Opens and closes the hotspot and drives the station's reconnects.
void monitor_task(void*) {
  for (;;) {
    vTaskDelay(pdMS_TO_TICKS(250));
    const uint32_t now = now_ms();
    const bool up = is_up();
    if (up) s_last_up_ms = now;
    const uint8_t clients = ap_client_count();
    if (clients) s_last_client_ms = now;
#if !BLELOC_ETHERNET
    maybe_connect(now, clients);
#endif
    bool want = s_ap_active;
    if (!s_uplink_configured) {
      want = true;
    } else if (!up && now - s_last_up_ms >= app::kApFallbackMs) {
      want = true;
    } else if (up && now - s_last_client_ms >= app::kApIdleCloseMs) {
      want = false;
    }
    if (want != s_ap_active) set_ap(want, now);
  }
}

}  // namespace

esp_err_t start(const Provisioning& prov, const uint8_t node_id[6]) {
  s_events = xEventGroupCreate();
  std::snprintf(s_hostname, sizeof(s_hostname), "bleloc-%02x%02x%02x", node_id[3], node_id[4], node_id[5]);
  std::snprintf(s_ap_ssid, sizeof(s_ap_ssid), "BLE-Loc-%02X%02X%02X", node_id[3], node_id[4], node_id[5]);
  copy_str(s_ap_password, sizeof(s_ap_password), prov.ap_password);
  s_uplink_configured = BLELOC_ETHERNET ? prov.has_key : prov.has_wifi();
  s_last_up_ms = now_ms();
  ESP_ERROR_CHECK(esp_event_handler_register(IP_EVENT, ESP_EVENT_ANY_ID, on_ip, nullptr));
#if BLELOC_ETHERNET
  esp_err_t err = start_ethernet();
#else
  esp_err_t err = start_wifi(prov);
#endif
  if (err != ESP_OK) return err;

  ESP_ERROR_CHECK(mdns_init());
  mdns_hostname_set(s_hostname);
  char instance[40];
  std::snprintf(instance, sizeof(instance), "BLE-Loc node %s", prov.name[0] ? prov.name : s_hostname);
  mdns_instance_name_set(instance);

  xTaskCreate(monitor_task, "netmon", 3072, nullptr, 3, nullptr);
  return ESP_OK;
}

bool is_up() { return s_events && (xEventGroupGetBits(s_events) & kUpBit); }

bool wait_up(TickType_t timeout) {
  return s_events && (xEventGroupWaitBits(s_events, kUpBit, pdFALSE, pdTRUE, timeout) & kUpBit);
}

bool was_ever_up() { return s_ever_up; }

bool ipv4(uint8_t out[4]) {
  esp_netif_ip_info_t info;
  if (!s_netif || esp_netif_get_ip_info(s_netif, &info) != ESP_OK) return false;
  std::memcpy(out, &info.ip.addr, 4);  // network byte order = printed order
  return true;
}

int8_t rssi() {
#if BLELOC_ETHERNET
  return 0;
#else
  wifi_ap_record_t ap;
  if (!s_connected || esp_wifi_sta_get_ap_info(&ap) != ESP_OK) return 0;
  return ap.rssi;
#endif
}

const char* hostname() { return s_hostname; }

Status status() {
  Status s;
  s.ethernet = BLELOC_ETHERNET;
  s.configured = s_uplink_configured;
  s.up = is_up();
  if (s.up) {
    ipv4(s.ip);
    s.up_for_ms = now_ms() - s_up_since_ms;
  }
#if !BLELOC_ETHERNET
  copy_str(s.ssid, sizeof(s.ssid), s_ssid);
  s.last_disconnect_reason = s_last_reason;
  wifi_ap_record_t ap;
  if (s_connected && esp_wifi_sta_get_ap_info(&ap) == ESP_OK) {
    s.rssi = ap.rssi;
    s.channel = ap.primary;
  }
#endif
  s.ap_active = s_ap_active;
  s.ap_secured = std::strlen(s_ap_password) >= 8;
  s.ap_clients = ap_client_count();
  copy_str(s.ap_ssid, sizeof(s.ap_ssid), s_ap_ssid);
  return s;
}

int scan(ScanResult* out, size_t cap) {
#if BLELOC_ETHERNET
  (void)out;
  (void)cap;
  return -1;
#else
  bool expected = false;
  if (!s_scanning.compare_exchange_strong(expected, true)) return -1;
  if (s_connecting) {
    esp_wifi_disconnect();  // a running connect attempt blocks the scan
    vTaskDelay(pdMS_TO_TICKS(300));
  }
  wifi_scan_config_t sc = {};
  esp_err_t err = esp_wifi_scan_start(&sc, true);
  if (err != ESP_OK) {
    vTaskDelay(pdMS_TO_TICKS(700));
    err = esp_wifi_scan_start(&sc, true);
  }
  int count = -1;
  if (err == ESP_OK) {
    uint16_t n = 0;
    esp_wifi_scan_get_ap_num(&n);
    ESP_LOGI(TAG, "scan found %u access points", n);
    if (n > 30) n = 30;
    auto* records = static_cast<wifi_ap_record_t*>(std::calloc(n ? n : 1, sizeof(wifi_ap_record_t)));
    if (records && esp_wifi_scan_get_ap_records(&n, records) == ESP_OK) {
      std::sort(records, records + n,
                [](const wifi_ap_record_t& a, const wifi_ap_record_t& b) { return a.rssi > b.rssi; });
      count = 0;
      for (uint16_t i = 0; i < n && size_t(count) < cap; ++i) {
        const char* ssid = reinterpret_cast<const char*>(records[i].ssid);
        if (!ssid[0]) continue;
        bool dup = false;
        for (int j = 0; j < count && !dup; ++j) dup = std::strcmp(out[j].ssid, ssid) == 0;
        if (dup) continue;
        ScanResult& r = out[count++];
        copy_str(r.ssid, sizeof(r.ssid), ssid);
        r.rssi = records[i].rssi;
        r.channel = records[i].primary;
        r.secured = records[i].authmode != WIFI_AUTH_OPEN;
      }
    } else {
      esp_wifi_clear_ap_list();
    }
    std::free(records);
  } else {
    ESP_LOGW(TAG, "scan: %s", esp_err_to_name(err));
  }
  s_scanning = false;
  return count;
#endif
}

bool provision_wifi(const char* ssid, const char* password, uint32_t timeout_ms, uint8_t* last_reason) {
#if BLELOC_ETHERNET
  (void)ssid;
  (void)password;
  (void)timeout_ms;
  if (last_reason) *last_reason = 0;
  return false;
#else
  if (s_connected || s_connecting) {
    esp_wifi_disconnect();
    vTaskDelay(pdMS_TO_TICKS(300));
  }
  configure_sta(ssid, password);
  s_last_reason = 0;
  s_backoff_ms = 1000;
  s_next_connect_ms = now_ms();
  s_connect_started_ms = now_ms() - kApClientRetryMs;  // connect now, even with hotspot clients
  s_uplink_configured = true;
  ESP_LOGI(TAG, "trying WLAN \"%s\" from Improv", ssid);
  const bool ok = wait_up(pdMS_TO_TICKS(timeout_ms));
  if (last_reason) *last_reason = s_last_reason;
  if (!ok) {
    s_uplink_configured = false;
    esp_wifi_disconnect();
    configure_sta("", "");
    ESP_LOGW(TAG, "Improv: WLAN \"%s\" not reachable", ssid);
  }
  return ok;
#endif
}

bool is_ap_address(uint32_t local_ipv4) {
  if (!s_ap_netif) return false;
  esp_netif_ip_info_t info;
  return esp_netif_get_ip_info(s_ap_netif, &info) == ESP_OK && info.ip.addr == local_ipv4;
}

}  // namespace network
