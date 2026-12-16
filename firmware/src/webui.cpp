// SPDX-License-Identifier: Apache-2.0
#include "webui.h"

#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>

#include "app_config.h"
#include "ble_scanner.h"
#include "bleloc_crypto.h"
#include "esp_app_desc.h"
#include "esp_http_server.h"
#include "esp_idf_version.h"
#include "esp_log.h"
#include "esp_random.h"
#include "esp_system.h"
#include "esp_timer.h"
#include "hex.h"
#include "lwip/sockets.h"
#include "mdns.h"
#include "network.h"
#include "reliability.h"
#include "transport.h"
#include "util.h"
#include "web_util.h"

static const char* TAG = "webui";

namespace webui {
namespace {

using bleloc::form_value;
using bleloc::html_escape;
using bleloc::json_escape;

// All handlers run in the single HTTP server task, so this state needs no lock.
Provisioning s_prov;
char s_node_id[13];
httpd_handle_t s_server = nullptr;

struct Session {
  bool used = false;
  char id[33] = {0};
  uint32_t last_ms = 0;
};
Session s_sessions[4];
uint32_t s_login_failures = 0;
uint32_t s_login_locked_until = 0;
esp_timer_handle_t s_restart_timer = nullptr;

constexpr const char* kCookie = "bleloc_sid";
constexpr uint32_t kMaxLoginFailures = 5;
constexpr uint32_t kLoginLockMs = 30 * 1000;

// ---------------------------------------------------------------- helpers

void schedule_restart() {
  if (!s_restart_timer) {
    esp_timer_create_args_t args = {};
    args.callback = [](void*) { esp_restart(); };
    args.name = "restart";
    esp_timer_create(&args, &s_restart_timer);
  }
  esp_timer_start_once(s_restart_timer, 1500 * 1000);
}

bool read_body(httpd_req_t* req, char* buf, size_t cap) {
  if (req->content_len <= 0 || req->content_len >= cap) return false;
  size_t got = 0;
  while (got < size_t(req->content_len)) {
    const int r = httpd_req_recv(req, buf + got, req->content_len - got);
    if (r == HTTPD_SOCK_ERR_TIMEOUT) continue;
    if (r <= 0) return false;
    got += size_t(r);
  }
  buf[got] = 0;
  return true;
}

// Rejects cross-site form posts. Browsers send Origin with every POST.
bool same_origin(httpd_req_t* req) {
  char origin[100];
  char host[80];
  const esp_err_t err = httpd_req_get_hdr_value_str(req, "Origin", origin, sizeof(origin));
  if (err == ESP_ERR_NOT_FOUND) return true;  // curl and other non-browser clients
  if (err != ESP_OK || httpd_req_get_hdr_value_str(req, "Host", host, sizeof(host)) != ESP_OK) return false;
  return std::strncmp(origin, "http://", 7) == 0 && std::strcmp(origin + 7, host) == 0;
}

bool session_valid(httpd_req_t* req) {
  char cookies[512];
  char sid[40];
  if (httpd_req_get_hdr_value_str(req, "Cookie", cookies, sizeof(cookies)) != ESP_OK) return false;
  if (!bleloc::cookie_value(cookies, kCookie, sid, sizeof(sid)) || std::strlen(sid) != 32) return false;
  const uint32_t now = now_ms();
  for (Session& s : s_sessions) {
    if (!s.used) continue;
    if (now - s.last_ms > app::kWebSessionIdleMs) {
      s.used = false;
      continue;
    }
    if (bleloc::equal_ct(reinterpret_cast<const uint8_t*>(s.id), reinterpret_cast<const uint8_t*>(sid), 32)) {
      s.last_ms = now;
      return true;
    }
  }
  return false;
}

const char* create_session() {
  Session* slot = &s_sessions[0];
  for (Session& s : s_sessions) {
    if (!s.used) {
      slot = &s;
      break;
    }
    if (s.last_ms < slot->last_ms) slot = &s;
  }
  uint8_t raw[16];
  esp_fill_random(raw, sizeof(raw));
  bleloc::to_hex(raw, sizeof(raw), slot->id);
  slot->used = true;
  slot->last_ms = now_ms();
  return slot->id;
}

void drop_sessions() {
  for (Session& s : s_sessions) s.used = false;
}

bool authorized(httpd_req_t* req) { return !s_prov.has_admin || session_valid(req); }

esp_err_t send_html(httpd_req_t* req, const std::string& body) {
  httpd_resp_set_type(req, "text/html; charset=utf-8");
  httpd_resp_set_hdr(req, "Cache-Control", "no-store");
  httpd_resp_set_hdr(req, "X-Frame-Options", "DENY");
  return httpd_resp_send(req, body.c_str(), body.size());
}

esp_err_t send_json(httpd_req_t* req, const std::string& body) {
  httpd_resp_set_type(req, "application/json");
  httpd_resp_set_hdr(req, "Cache-Control", "no-store");
  return httpd_resp_send(req, body.c_str(), body.size());
}

esp_err_t redirect(httpd_req_t* req, const char* location) {
  httpd_resp_set_status(req, "303 See Other");
  httpd_resp_set_hdr(req, "Location", location);
  return httpd_resp_send(req, nullptr, 0);
}

esp_err_t forbidden(httpd_req_t* req) {
  httpd_resp_set_status(req, "403 Forbidden");
  httpd_resp_set_type(req, "text/plain");
  return httpd_resp_sendstr(req, "Forbidden");
}

esp_err_t unauthorized_json(httpd_req_t* req) {
  httpd_resp_set_status(req, "401 Unauthorized");
  return send_json(req, "{\"error\":\"login required\"}");
}

const char* reset_reason() {
  switch (esp_reset_reason()) {
    case ESP_RST_POWERON: return "power on";
    case ESP_RST_SW: return "restart";
    case ESP_RST_PANIC: return "crash";
    case ESP_RST_INT_WDT:
    case ESP_RST_TASK_WDT:
    case ESP_RST_WDT: return "watchdog";
    case ESP_RST_BROWNOUT: return "brownout";
    case ESP_RST_DEEPSLEEP: return "deep sleep";
    case ESP_RST_EXT: return "reset pin";
    default: return "other";
  }
}

std::string ip_str(const uint8_t ip[4]) {
  char buf[16];
  std::snprintf(buf, sizeof(buf), "%u.%u.%u.%u", ip[0], ip[1], ip[2], ip[3]);
  return buf;
}

std::string key_fingerprint() {
  if (!s_prov.has_key) return "";
  uint8_t digest[32];
  bleloc::sha256(s_prov.key, sizeof(s_prov.key), digest);
  char hex[9];
  bleloc::to_hex(digest, 4, hex);
  return hex;
}

// ---------------------------------------------------------------- pages

const char kHead[] = R"HTML(<!DOCTYPE html><html lang=en><head><meta charset=utf-8>
<meta name=viewport content="width=device-width,initial-scale=1"><title>BLE-Loc node</title><style>
:root{--bg:#f5f6f8;--card:#fff;--fg:#1f2937;--mute:#6b7280;--line:#d1d5db;--acc:#2563eb;--bad:#b91c1c;--ok:#15803d}
@media(prefers-color-scheme:dark){:root{--bg:#111827;--card:#1f2937;--fg:#e5e7eb;--mute:#9ca3af;--line:#374151;--acc:#60a5fa;--bad:#f87171;--ok:#4ade80}}
*{box-sizing:border-box}body{font-family:system-ui,-apple-system,sans-serif;background:var(--bg);color:var(--fg);margin:0;padding:1rem}
main{max-width:34rem;margin:0 auto}header{display:flex;justify-content:space-between;align-items:center;gap:1rem}
h1{font-size:1.3rem;margin:.2rem 0}h2{font-size:1rem;margin:0 0 .6rem}
section,fieldset{background:var(--card);border:1px solid var(--line);border-radius:.6rem;padding:1rem;margin:1rem 0}
fieldset legend{font-weight:600;padding:0 .3rem}label{display:block;margin-top:.8rem;font-weight:600;font-size:.92rem}
label small,.mute{font-weight:400;color:var(--mute)}
input{width:100%;padding:.55rem;border:1px solid var(--line);border-radius:.4rem;font-size:1rem;background:var(--bg);color:var(--fg)}
input[type=checkbox]{width:auto;margin-right:.4rem}
button{padding:.6rem 1rem;border:0;border-radius:.4rem;background:var(--acc);color:#fff;font-size:1rem;cursor:pointer}
button.sec{background:transparent;color:var(--acc);border:1px solid var(--acc)}button.bad{background:var(--bad)}
.row{display:flex;gap:.5rem;align-items:center}.row input{flex:1}
dl{display:grid;grid-template-columns:max-content 1fr;gap:.35rem 1rem;margin:0}dt{color:var(--mute)}dd{margin:0;word-break:break-word}
.msg{padding:.7rem;border-radius:.4rem;margin:1rem 0;border:1px solid var(--line)}.err{border-color:var(--bad);color:var(--bad)}.okm{border-color:var(--ok)}
#nets button{display:flex;justify-content:space-between;width:100%;margin-top:.3rem;background:var(--bg);color:var(--fg);border:1px solid var(--line)}
code{font-family:ui-monospace,monospace}.actions{display:flex;gap:.6rem;flex-wrap:wrap}
</style></head><body><main>)HTML";

const char kFoot[] = "</main></body></html>";

std::string page_message(const char* title, const std::string& text_html) {
  std::string h = kHead;
  h += "<h1>";
  h += title;
  h += "</h1><section>";
  h += text_html;
  h += "</section>";
  h += kFoot;
  return h;
}

std::string page_login(const char* error) {
  std::string h = kHead;
  h += "<h1>BLE-Loc node <code>";
  h += s_node_id;
  h += "</code></h1>";
  if (error) h += std::string("<p class='msg err'>") + error + "</p>";
  h += "<form method=post action=/login><fieldset><legend>Login</legend>"
       "<label>Admin password</label><input name=password type=password autocomplete=current-password "
       "required autofocus><p><button type=submit>Log in</button></p></fieldset></form>";
  h += "<p class=mute>Forgot the password? Hold the button for 5 s while powering the node on to reset it.</p>";
  h += kFoot;
  return h;
}

std::string page_main(const char* error) {
  const bool first_setup = !s_prov.has_admin;
  std::string h = kHead;
  h.reserve(9000);
  h += "<header><div><h1>";
  h += s_prov.name[0] ? html_escape(s_prov.name) : std::string("BLE-Loc node");
  h += "</h1><span class=mute>Node id <code>";
  h += s_node_id;
  h += "</code></span></div>";
  if (s_prov.has_admin)
    h += "<form method=post action=/logout><button class=sec type=submit>Log out</button></form>";
  h += "</header>";

  if (error) h += std::string("<p class='msg err'>") + html_escape(error) + "</p>";
  if (!s_prov.has_key && s_prov.has_wifi())
    h += "<p class=msg>This node is on the WLAN and waits for its adoption: open BLE-Loc, <i>Knoten</i>, and "
         "click <i>&Uuml;bernehmen</i>, or confirm the discovered node in Home Assistant. Key and server address "
         "arrive by themselves.</p>";
  else if (!s_prov.has_key)
    h += "<p class=msg>First setup: enter only the WLAN and save. The node then joins the WLAN and appears in "
         "BLE-Loc under <i>Knoten</i> and in Home Assistant; one click there adopts it. Leave the server fields "
         "empty.</p>";
  else if (first_setup)
    h += "<p class='msg err'>No admin password set: anyone in your network can change this node.</p>";

  h += "<section><h2>Status</h2><dl id=st><dt>Loading</dt><dd></dd></dl></section>";

  h += "<form method=post action=/settings autocomplete=off>";
#if !BLELOC_ETHERNET
  h += "<fieldset><legend>WLAN</legend><label>Network name (SSID)</label><div class=row>"
       "<input name=ssid id=ssid maxlength=32 required value=\"";
  h += html_escape(s_prov.ssid);
  h += "\"><button type=button class=sec onclick=scan(this)>Scan</button></div><div id=nets></div>"
       "<label>Password <small>empty keeps the current one</small></label>"
       "<input name=password class=pw type=password maxlength=64 autocomplete=new-password placeholder=\"";
  h += s_prov.password[0] ? "unchanged" : "none";
  h += "\"></fieldset>";
#endif
  char port[8];
  std::snprintf(port, sizeof(port), "%u", s_prov.server_port ? s_prov.server_port : bleloc::kDefaultPort);
  h += "<fieldset><legend>Server</legend>"
       "<label>Host <small>name or IP, empty finds the server via mDNS</small></label>"
       "<input name=server_host maxlength=63 placeholder=\"automatic\" value=\"";
  h += html_escape(s_prov.server_host);
  h += "\"><label>UDP port</label><input name=server_port type=number min=1 max=65535 value=";
  h += port;
  h += "><label>Node key <small>64 hex characters from the server; HMAC-SHA256 signs every frame</small></label>"
       "<input name=key class=pw type=password maxlength=95 spellcheck=false placeholder=\"";
  h += s_prov.has_key ? "set, fingerprint " + key_fingerprint() + ", empty keeps it"
                       : std::string("leave empty: BLE-Loc sends it on adoption");
  h += "\"><label>Node name <small>optional, e.g. the room</small></label><input name=name maxlength=32 value=\"";
  h += html_escape(s_prov.name);
  h += "\"></fieldset>";

  h += "<fieldset><legend>Access</legend><label>Admin password <small>";
  h += first_setup ? "optional, at least 8 characters; BLE-Loc or Home Assistant can set it on adoption"
                   : "empty keeps the current one";
  h += "</small></label><input name=admin class=pw type=password minlength=8 maxlength=63 "
       "autocomplete=new-password>";
  h += "<label>Repeat admin password</label><input name=admin2 class=pw type=password maxlength=63 "
       "autocomplete=new-password>"
       "<label>Hotspot password <small>WPA2, 8 to 63 characters; empty: ";
  h += s_prov.ap_password[0] ? "keeps the current one" : "uses the admin password";
  h += "</small></label><input name=ap_password class=pw type=password minlength=8 maxlength=63 "
       "autocomplete=new-password>"
       "<label><input type=checkbox onclick=\"document.querySelectorAll('.pw').forEach(e=>e.type=this.checked?'text':'password')\">"
       "Show passwords</label></fieldset>"
       "<p><button type=submit>Save and restart</button></p></form>";

  h += "<section><h2>Maintenance</h2><div class=actions>"
       "<form method=post action=/reboot><button class=sec type=submit>Restart</button></form>"
       "<form method=post action=/factory-reset onsubmit=\"return confirm('Erase WLAN, server, key and "
       "passwords? The node then opens its setup hotspot.')\"><button class=bad type=submit>Factory reset"
       "</button></form></div><p class=mute>The fallback hotspot <code>";
  h += network::status().ap_ssid;
  h += "</code> opens when the node is offline for more than a minute. Its setup page is "
       "<code>http://192.168.4.1/</code>.</p></section>";

  h += R"JS(<script>
const $=s=>document.querySelector(s);
function up(s){const d=Math.floor(s/86400),h=Math.floor(s%86400/3600),m=Math.floor(s%3600/60);return(d?d+' d ':'')+h+' h '+m+' min'}
function rows(j){const n=j.net,s=j.server,r=[];
r.push(['Firmware',j.firmware+' on '+j.board]);
r.push(['Uptime',up(j.uptime_s)+' (last reset: '+j.reset_reason+')']);
if(n.ethernet)r.push(['Ethernet',n.up?n.ip:'no link']);
else r.push(['WLAN',n.up?n.ssid+', '+n.ip+', '+n.rssi+' dBm, channel '+n.channel:(n.configured?'connecting to '+n.ssid+(n.reason?' (last error '+n.reason+')':''):'not configured')]);
r.push(['Address',n.hostname+'.local']);
r.push(['Hotspot',n.ap.active?n.ap.ssid+(n.ap.secured?' (WPA2)':' (open)')+', '+n.ap.clients+' client(s)':'off']);
let sv=s.host?s.host+':'+s.port:'automatic (mDNS)';
if(!j.has_key)sv+=', no node key';else if(s.state)sv+=', '+s.state+(s.address&&s.address!='0.0.0.0'?' ('+s.address+')':'')+(s.last_rx_s>=0?', last frame '+s.last_rx_s+' s ago':'');
r.push(['Server',sv]);
r.push(['Bluetooth',j.ble.adverts+' adverts, '+j.ble.dropped+' dropped']);
r.push(['Memory',Math.round(j.heap_free/1024)+' KiB free, lowest '+Math.round(j.heap_min/1024)+' KiB']);
return r}
async function refresh(){try{const res=await fetch('/api/status',{cache:'no-store'});
if(res.status==401){location.reload();return}
const dl=$('#st');dl.replaceChildren();for(const[k,v]of rows(await res.json())){const t=document.createElement('dt');t.textContent=k;const d=document.createElement('dd');d.textContent=v;dl.append(t,d)}
}catch(e){}}
async function scan(b){b.disabled=true;b.textContent='Scanning';const box=$('#nets');
try{const res=await fetch('/api/scan',{cache:'no-store'});const j=await res.json();box.replaceChildren();
if(!j.networks){box.textContent='Radio busy, try again.';}
else if(!j.networks.length){box.textContent='No networks found, scan again.';}
else for(const n of j.networks){const e=document.createElement('button');e.type='button';
const a=document.createElement('span');a.textContent=n.ssid;const c=document.createElement('span');c.className='mute';
c.textContent=n.rssi+' dBm'+(n.secured?'':', open');e.append(a,c);e.onclick=()=>{$('#ssid').value=n.ssid;box.replaceChildren()};box.append(e)}
}catch(e){box.textContent='Scan failed.'}b.disabled=false;b.textContent='Scan'}
refresh();setInterval(refresh,3000);
</script>)JS";
  h += kFoot;
  return h;
}

// ---------------------------------------------------------------- handlers

esp_err_t handle_root(httpd_req_t* req) {
  if (!authorized(req)) return send_html(req, page_login(nullptr));
  return send_html(req, page_main(nullptr));
}

esp_err_t handle_login(httpd_req_t* req) {
  if (!same_origin(req)) return forbidden(req);
  if (!s_prov.has_admin) return redirect(req, "/");
  char body[256];
  char password[80];
  if (!read_body(req, body, sizeof(body))) return send_html(req, page_login("Invalid request."));
  const uint32_t now = now_ms();
  if (s_login_failures >= kMaxLoginFailures && !bleloc::time_reached(now, s_login_locked_until))
    return send_html(req, page_login("Too many failed attempts. Wait 30 seconds."));
  form_value(body, "password", password, sizeof(password));
  if (!s_prov.check_admin_password(password)) {
    if (++s_login_failures >= kMaxLoginFailures) s_login_locked_until = now + kLoginLockMs;
    ESP_LOGW(TAG, "failed login");
    return send_html(req, page_login("Wrong password."));
  }
  s_login_failures = 0;
  std::string cookie = std::string(kCookie) + "=" + create_session() + "; Path=/; HttpOnly; SameSite=Strict";
  httpd_resp_set_hdr(req, "Set-Cookie", cookie.c_str());
  return redirect(req, "/");
}

esp_err_t handle_logout(httpd_req_t* req) {
  if (!same_origin(req)) return forbidden(req);
  drop_sessions();
  httpd_resp_set_hdr(req, "Set-Cookie", "bleloc_sid=; Path=/; Max-Age=0; HttpOnly; SameSite=Strict");
  return redirect(req, "/");
}

esp_err_t handle_settings(httpd_req_t* req) {
  if (!same_origin(req) || !authorized(req)) return forbidden(req);
  static char body[2048];
  if (!read_body(req, body, sizeof(body))) return send_html(req, page_main("Invalid request."));

  Provisioning p = s_prov;
  char value[200];
#if !BLELOC_ETHERNET
  form_value(body, "ssid", value, sizeof(value));
  if (!value[0] || std::strlen(value) > 32) return send_html(req, page_main("Enter the WLAN name (up to 32 characters)."));
  const bool same_ssid = std::strcmp(value, s_prov.ssid) == 0;
  copy_str(p.ssid, sizeof(p.ssid), value);
  form_value(body, "password", value, sizeof(value));
  if (std::strlen(value) > 64) return send_html(req, page_main("The WLAN password is too long."));
  if (value[0] && std::strlen(value) < 8) return send_html(req, page_main("WPA2 passwords have at least 8 characters."));
  if (value[0] || !same_ssid) copy_str(p.password, sizeof(p.password), value);
#endif

  form_value(body, "server_host", value, sizeof(value));
  bleloc::trim(value);
  char port_text[8];
  form_value(body, "server_port", port_text, sizeof(port_text));
  bleloc::trim(port_text);
  std::string host_port = value;
  if (port_text[0]) host_port += std::string(value[0] ? ":" : "") + port_text;
  if (!value[0]) {
    // Automatic discovery: the port field still applies to a later manual host.
    p.server_host[0] = 0;
    const long port = port_text[0] ? std::strtol(port_text, nullptr, 10) : bleloc::kDefaultPort;
    if (port < 1 || port > 65535) return send_html(req, page_main("Invalid server port."));
    p.server_port = uint16_t(port);
  } else if (!bleloc::parse_host_port(host_port.c_str(), p.server_host, sizeof(p.server_host), &p.server_port,
                                      bleloc::kDefaultPort)) {
    return send_html(req, page_main("Invalid server host or port."));
  }

  form_value(body, "key", value, sizeof(value));
  bleloc::trim(value);
  if (value[0]) {
    if (!bleloc::parse_hex(value, p.key, sizeof(p.key)))
      return send_html(req, page_main("The node key must have exactly 64 hex characters."));
    p.has_key = true;
  }

  form_value(body, "name", value, sizeof(value));
  bleloc::trim(value);
  if (std::strlen(value) > 32) return send_html(req, page_main("The name is too long."));
  copy_str(p.name, sizeof(p.name), value);

  char admin[80];
  char admin2[80];
  form_value(body, "admin", admin, sizeof(admin));
  form_value(body, "admin2", admin2, sizeof(admin2));
  if (admin[0]) {
    if (std::strlen(admin) < 8 || std::strlen(admin) > 63)
      return send_html(req, page_main("The admin password needs 8 to 63 characters."));
    if (std::strcmp(admin, admin2) != 0) return send_html(req, page_main("The admin passwords differ."));
  }

  form_value(body, "ap_password", value, sizeof(value));
  if (value[0]) {
    if (std::strlen(value) < 8 || std::strlen(value) > 63)
      return send_html(req, page_main("The hotspot password needs 8 to 63 characters."));
    copy_str(p.ap_password, sizeof(p.ap_password), value);
  } else if (admin[0] && (!s_prov.ap_password[0] || s_prov.check_admin_password(s_prov.ap_password))) {
    // The hotspot password follows the admin password until it gets its own.
    copy_str(p.ap_password, sizeof(p.ap_password), admin);
  }
  if (admin[0]) p.set_admin_password(admin);

  if (config_store::save_provisioning(p) != ESP_OK) return send_html(req, page_main("Saving failed."));
  s_prov = p;
  drop_sessions();
  ESP_LOGI(TAG, "settings saved, restarting");

  std::string text = "<p>The node restarts now";
#if !BLELOC_ETHERNET
  text += " and connects to <b>" + html_escape(p.ssid) + "</b>";
#endif
  text += ".</p><p>Afterwards the web UI is at <a href=\"http://" + std::string(network::hostname()) +
          ".local/\">http://" + network::hostname() + ".local/</a>.";
  if (!p.has_key)
    text += " Then open BLE-Loc, <i>Knoten</i>, and click <i>&Uuml;bernehmen</i> next to this node (or confirm it "
            "in Home Assistant).";
  text += " If it cannot connect, the hotspot <code>" + std::string(network::status().ap_ssid) +
          "</code> opens again after a minute.</p>";
  esp_err_t err = send_html(req, page_message("Saved", text));
  schedule_restart();
  return err;
}

esp_err_t handle_reboot(httpd_req_t* req) {
  if (!same_origin(req) || !authorized(req)) return forbidden(req);
  esp_err_t err = send_html(req, page_message("Restarting", "<p>The node restarts. <a href=/>Reload</a> in a few seconds.</p>"));
  schedule_restart();
  return err;
}

esp_err_t handle_factory_reset(httpd_req_t* req) {
  if (!same_origin(req) || !authorized(req)) return forbidden(req);
  config_store::factory_reset();
  ESP_LOGW(TAG, "factory reset from the web UI");
  esp_err_t err = send_html(req, page_message("Reset", std::string("<p>All settings are erased. Connect to the hotspot <code>") +
                                                           network::status().ap_ssid + "</code> to set the node up again.</p>"));
  schedule_restart();
  return err;
}

esp_err_t handle_status(httpd_req_t* req) {
  if (!authorized(req)) {
    // Enough for an adoption by the server; network details only after login.
    return send_json(req, "{\"node_id\":\"" + std::string(s_node_id) + "\",\"board\":\"" BLELOC_BOARD
                              "\",\"firmware\":\"" + json_escape(esp_app_get_description()->version) +
                              "\",\"has_key\":" + (s_prov.has_key ? "true" : "false") +
                              ",\"admin_set\":true,\"login_required\":true}");
  }
  const network::Status n = network::status();
  const transport::Status t = transport::status();
  char buf[160];
  std::string j = "{";
  j += "\"node_id\":\"" + std::string(s_node_id) + "\",\"name\":\"" + json_escape(s_prov.name) + "\"";
  j += ",\"board\":\"" BLELOC_BOARD "\",\"firmware\":\"" + json_escape(esp_app_get_description()->version) + "\"";
  std::snprintf(buf, sizeof(buf), ",\"idf\":\"%s\",\"uptime_s\":%lu,\"heap_free\":%lu,\"heap_min\":%lu",
                esp_get_idf_version(), static_cast<unsigned long>(esp_timer_get_time() / 1000000),
                static_cast<unsigned long>(esp_get_free_heap_size()),
                static_cast<unsigned long>(esp_get_minimum_free_heap_size()));
  j += buf;
  j += ",\"reset_reason\":\"" + std::string(reset_reason()) + "\"";
  j += std::string(",\"has_key\":") + (s_prov.has_key ? "true" : "false");
  j += ",\"key_fingerprint\":\"" + key_fingerprint() + "\"";
  j += std::string(",\"admin_set\":") + (s_prov.has_admin ? "true" : "false");

  j += std::string(",\"net\":{\"ethernet\":") + (n.ethernet ? "true" : "false");
  j += std::string(",\"configured\":") + (n.configured ? "true" : "false");
  j += std::string(",\"up\":") + (n.up ? "true" : "false");
  j += ",\"ssid\":\"" + json_escape(n.ssid) + "\",\"ip\":\"" + ip_str(n.ip) + "\"";
  std::snprintf(buf, sizeof(buf), ",\"rssi\":%d,\"channel\":%u,\"reason\":%u,\"up_s\":%lu", n.rssi, n.channel,
                n.last_disconnect_reason, static_cast<unsigned long>(n.up_for_ms / 1000));
  j += buf;
  j += ",\"hostname\":\"" + std::string(network::hostname()) + "\"";
  j += std::string(",\"ap\":{\"active\":") + (n.ap_active ? "true" : "false");
  j += std::string(",\"secured\":") + (n.ap_secured ? "true" : "false");
  std::snprintf(buf, sizeof(buf), ",\"clients\":%u", n.ap_clients);
  j += buf;
  j += ",\"ssid\":\"" + json_escape(n.ap_ssid) + "\"}}";

  j += ",\"server\":{\"host\":\"" + json_escape(s_prov.server_host) + "\"";
  std::snprintf(buf, sizeof(buf), ",\"port\":%u", s_prov.server_port);
  j += buf;
  j += std::string(",\"state\":\"") + (t.started ? t.state : "") + "\"";
  j += ",\"address\":\"" + ip_str(t.server_ip) + "\"";
  std::snprintf(buf, sizeof(buf), ",\"last_rx_s\":%ld,\"frames_sent\":%lu,\"boot_count\":%lu}",
                t.last_rx_age_ms ? long(t.last_rx_age_ms / 1000) : -1L, static_cast<unsigned long>(t.frames_sent),
                static_cast<unsigned long>(t.boot_count));
  j += buf;

  std::snprintf(buf, sizeof(buf), ",\"ble\":{\"adverts\":%lu,\"dropped\":%lu}}",
                static_cast<unsigned long>(ble::adverts_seen()), static_cast<unsigned long>(ble::dropped()));
  j += buf;
  return send_json(req, j);
}

esp_err_t handle_scan(httpd_req_t* req) {
  if (!authorized(req)) return unauthorized_json(req);
  static network::ScanResult results[20];
  const int n = network::scan(results, 20);
  if (n < 0) return send_json(req, "{\"networks\":null}");
  std::string j = "{\"networks\":[";
  char buf[64];
  for (int i = 0; i < n; ++i) {
    if (i) j += ",";
    j += "{\"ssid\":\"" + json_escape(results[i].ssid) + "\"";
    std::snprintf(buf, sizeof(buf), ",\"rssi\":%d,\"channel\":%u,\"secured\":%s}", results[i].rssi,
                  results[i].channel, results[i].secured ? "true" : "false");
    j += buf;
  }
  j += "]}";
  return send_json(req, j);
}

esp_err_t adopt_reply(httpd_req_t* req, const char* status, const char* error) {
  httpd_resp_set_status(req, status);
  if (!error) return send_json(req, "{\"ok\":true}");
  return send_json(req, std::string("{\"ok\":false,\"error\":\"") + json_escape(error) + "\"}");
}

// Home Assistant hands over the node key and server address. Only an
// unclaimed node (no key, no admin password) accepts it.
esp_err_t handle_adopt(httpd_req_t* req) {
  if (!same_origin(req)) return forbidden(req);
  if (s_prov.has_key) return adopt_reply(req, "403 Forbidden", "already adopted");
  char body[512];
  if (!read_body(req, body, sizeof(body))) return adopt_reply(req, "400 Bad Request", "invalid request");
  if (s_prov.has_admin && !authorized(req)) {
    // Someone set an admin password on the hotspot page: the adopter must know it.
    // Home Assistant sends the password the user types as "admin", BLE-Loc as "current_admin".
    char current[80];
    char again[80];
    form_value(body, "current_admin", current, sizeof(current));
    form_value(body, "admin", again, sizeof(again));
    if (!s_prov.check_admin_password(current) && !s_prov.check_admin_password(again))
      return adopt_reply(req, "401 Unauthorized", "admin password required");
  }

  Provisioning p = s_prov;
  char value[200];
  form_value(body, "key", value, sizeof(value));
  bleloc::trim(value);
  if (!bleloc::parse_hex(value, p.key, sizeof(p.key)))
    return adopt_reply(req, "400 Bad Request", "key must have 64 hex characters");
  p.has_key = true;

  char host[80];
  char port[8];
  form_value(body, "server_host", host, sizeof(host));
  form_value(body, "server_port", port, sizeof(port));
  bleloc::trim(host);
  bleloc::trim(port);
  const long port_value = port[0] ? std::strtol(port, nullptr, 10) : bleloc::kDefaultPort;
  if (port_value < 1 || port_value > 65535) return adopt_reply(req, "400 Bad Request", "invalid server_port");
  std::string host_port = std::string(host) + (host[0] ? ":" + std::to_string(port_value) : "");
  if (host[0] && !bleloc::parse_host_port(host_port.c_str(), p.server_host, sizeof(p.server_host), &p.server_port,
                                          bleloc::kDefaultPort))
    return adopt_reply(req, "400 Bad Request", "invalid server_host");
  if (!host[0]) {
    p.server_host[0] = 0;
    p.server_port = uint16_t(port_value);
  }

  form_value(body, "name", value, sizeof(value));
  bleloc::trim(value);
  if (std::strlen(value) > 32) return adopt_reply(req, "400 Bad Request", "name too long");
  if (value[0]) copy_str(p.name, sizeof(p.name), value);

  form_value(body, "admin", value, sizeof(value));
  if (value[0]) {
    if (std::strlen(value) < 8 || std::strlen(value) > 63)
      return adopt_reply(req, "400 Bad Request", "admin password needs 8 to 63 characters");
    if (!p.ap_password[0]) copy_str(p.ap_password, sizeof(p.ap_password), value);
    p.set_admin_password(value);
  }

  if (config_store::save_provisioning(p) != ESP_OK) return adopt_reply(req, "500 Internal Server Error", "saving failed");
  s_prov = p;
  ESP_LOGI(TAG, "adopted, server %s:%u, restarting", p.server_host[0] ? p.server_host : "(mDNS)", p.server_port);
  esp_err_t err = adopt_reply(req, "200 OK", nullptr);
  schedule_restart();
  return err;
}

void announce_node() {
  mdns_service_remove("_bleloc-node", "_tcp");
  // Only the node key makes a node adopted; an admin password alone does not.
  const char* adopted = s_prov.has_key ? "1" : "0";
  mdns_txt_item_t txt[] = {
      {"id", s_node_id},
      {"adopted", adopted},
      {"board", BLELOC_BOARD},
      {"fw", esp_app_get_description()->version},
      {"name", s_prov.name},
  };
  mdns_service_add(nullptr, "_bleloc-node", "_tcp", 80, txt, sizeof(txt) / sizeof(txt[0]));
}

// Captive portal: phones probe fixed URLs (generate_204, hotspot-detect.html).
// On the hotspot every unknown URL redirects to the setup page.
esp_err_t handle_404(httpd_req_t* req, httpd_err_code_t) {
  const int fd = httpd_req_to_sockfd(req);
  sockaddr_storage addr = {};
  socklen_t len = sizeof(addr);
  uint32_t local = 0;
  if (getsockname(fd, reinterpret_cast<sockaddr*>(&addr), &len) == 0) {
    if (addr.ss_family == AF_INET) {
      local = reinterpret_cast<sockaddr_in*>(&addr)->sin_addr.s_addr;
    } else if (addr.ss_family == AF_INET6) {
      std::memcpy(&local, reinterpret_cast<sockaddr_in6*>(&addr)->sin6_addr.s6_addr + 12, 4);  // ::ffff:a.b.c.d
    }
  }
  if (network::is_ap_address(local)) {
    httpd_resp_set_status(req, "302 Found");
    httpd_resp_set_hdr(req, "Location", "http://192.168.4.1/");
    return httpd_resp_send(req, nullptr, 0);
  }
  httpd_resp_set_status(req, "404 Not Found");
  httpd_resp_set_type(req, "text/plain");
  return httpd_resp_sendstr(req, "Not found");
}

void add(httpd_handle_t server, const char* uri, httpd_method_t method, esp_err_t (*handler)(httpd_req_t*)) {
  httpd_uri_t u = {};
  u.uri = uri;
  u.method = method;
  u.handler = handler;
  ESP_ERROR_CHECK(httpd_register_uri_handler(server, &u));
}

}  // namespace

void start(const Provisioning& prov, const uint8_t node_id[6]) {
  s_prov = prov;
  bleloc::to_hex(node_id, 6, s_node_id);

  httpd_config_t cfg = HTTPD_DEFAULT_CONFIG();
  cfg.stack_size = 8192;
  cfg.max_uri_handlers = 12;
  cfg.max_open_sockets = 4;  // lwIP allows 10 sockets; transport, DNS and OTA need some
  cfg.lru_purge_enable = true;
  httpd_handle_t server = nullptr;
  ESP_ERROR_CHECK(httpd_start(&server, &cfg));
  add(server, "/", HTTP_GET, handle_root);
  add(server, "/login", HTTP_POST, handle_login);
  add(server, "/logout", HTTP_POST, handle_logout);
  add(server, "/settings", HTTP_POST, handle_settings);
  add(server, "/reboot", HTTP_POST, handle_reboot);
  add(server, "/factory-reset", HTTP_POST, handle_factory_reset);
  add(server, "/api/status", HTTP_GET, handle_status);
  add(server, "/api/scan", HTTP_GET, handle_scan);
  add(server, "/api/adopt", HTTP_POST, handle_adopt);
  httpd_register_err_handler(server, HTTPD_404_NOT_FOUND, handle_404);
  mdns_service_add(nullptr, "_http", "_tcp", 80, nullptr, 0);
  announce_node();
  s_server = server;
  ESP_LOGI(TAG, "web UI on port 80 (%s)", prov.has_admin ? "login required" : "no admin password set");
}

void reload() {
  if (!s_server) return;
  httpd_queue_work(
      s_server, [](void*) { config_store::load_provisioning(&s_prov); }, nullptr);
}

}  // namespace webui
