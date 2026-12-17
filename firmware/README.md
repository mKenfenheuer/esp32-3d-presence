# BLE-Loc node firmware

The node firmware scans Bluetooth Low Energy (BLE) advertisements and sends every raw RSSI value as a signed UDP frame to the BLE-Loc server. The node does not smooth or locate anything; the server does all calculations. The protocol is specified in [docs/protocol.md](../docs/protocol.md), the payload schema in [proto/bleloc.proto](../proto/bleloc.proto).

The firmware is an independent implementation based on the Bluetooth Core Specification, the Espressif documentation and the protocol document. It contains no ESPresense code.

## Supported boards

| Environment | Board | Chip | LED | Button | Fingerprint table |
| --- | --- | --- | --- | --- | --- |
| `nanoc6` (default) | M5Stack NanoC6 | ESP32-C6 | blue LED, GPIO7 | GPIO9 | 200 |
| `waveshare-c6-lcd147` | Waveshare ESP32-C6-LCD-1.47 | ESP32-C6 | WS2812 RGB LED, GPIO8 (display not used) | GPIO9 (BOOT) | 200 |
| `atoms3lite` | M5Stack Atom S3 Lite | ESP32-S3 | WS2812 RGB LED, GPIO35 | GPIO41 | 150 |
| `xiao-esp32s3` | Seeed Studio XIAO ESP32S3 | ESP32-S3 | yellow LED, GPIO21, active low | GPIO0 (BOOT) | 150 |
| `waveshare-s3-zero` | Waveshare ESP32-S3-Zero | ESP32-S3 | WS2812 RGB LED, GPIO21 | GPIO0 (BOOT) | 150 |
| `esp32c3` | ESP32-C3-DevKitM-1 | ESP32-C3 | WS2812 RGB LED, GPIO8 | GPIO9 | 100 |
| `esp32poe` | Olimex ESP32-POE | ESP32 | none | GPIO34 (BUT1) | 45 |

`esptool.py flash_id` tells boards with the same chip apart: the XIAO ESP32S3 reports *Embedded PSRAM 8MB*, the Atom S3 Lite *Embedded Flash 8MB*. The NanoC6 and the Waveshare board both carry an ESP32-C6FH4; check the board itself.

All boards use the same 4 MB partition table with two OTA slots ([partitions.csv](partitions.csv)). The `esp32poe` build uses Ethernet (LAN8720, DHCP) instead of WLAN.

LED and button are build flags in [platformio.ini](platformio.ini): `BLELOC_LED_GPIO` and `BLELOC_BUTTON_GPIO` (`-1` disables them), `BLELOC_LED_TYPE` (`1` plain LED, `2` one WS2812 RGB LED) and `BLELOC_LED_ACTIVE_HIGH` (`0` for LEDs that light when the pin is low). A new board needs one more environment with these flags.

## Build and flash

Requirements: PlatformIO Core 6.1 or later. The first build downloads the pioarduino platform (ESP-IDF 5.5), the nanopb library and the `espressif/mdns` component.

```sh
cd firmware
pio run -e nanoc6                     # build
pio run -e nanoc6 -t upload           # flash via USB
pio device monitor -e nanoc6          # serial log, 115200 baud
```

The firmware version comes from [version.txt](version.txt). The image for over-the-air updates is `.pio/build/<env>/firmware.bin`. The server needs its SHA-256:

```sh
shasum -a 256 .pio/build/nanoc6/firmware.bin
```

## First setup

**With Home Assistant (recommended):** the BLE-Loc app and integration must be installed.

1. Flash the node and power it. Without WLAN credentials it advertises itself via Bluetooth.
2. Home Assistant finds it through a Bluetooth adapter or an ESPHome Bluetooth proxy and shows *BLE-Loc node XXXXXX* under *Settings → Devices & services → Discovered*, also in the Companion app.
3. Confirm, choose the WLAN and enter its password (and, for the first node, an admin password for the node's web page). Home Assistant sends the WLAN credentials via Bluetooth, gets the node's address back, has the server create the node key and hands key and server address to the node.
4. The node restarts and appears under *Nodes* in the BLE-Loc web UI. Place it in the floor plan.

Home Assistant also finds nodes that already have WLAN credentials but no key, via mDNS (`_bleloc-node._tcp`, TXT `adopted=0`). Technically the Bluetooth part is the open Improv Wi-Fi BLE protocol; the node leaves out the Improv service data, so Home Assistant shows it as a BLE-Loc node and not as a generic Improv device.

**Without Home Assistant, via the hotspot:**

1. Add the node in the server web UI under *Nodes*. The server shows a 64-character node key. The node id is the base MAC address of the ESP32; it appears on the node's web page and in the serial log (`BLE-Loc node 0.1.0 on m5stack-nanoc6, id 240ac4123456`).
2. Power the node. Without setup data it opens the open WLAN hotspot `BLE-Loc-XXXXXX` (last three bytes of the node id).
3. Connect a phone or laptop to the hotspot. The setup page opens automatically; otherwise open `http://192.168.4.1/`.
4. Enter the WLAN name (the *Scan* button lists nearby networks) and password, the node key, optionally a name such as the room, and an admin password for the web page. Leave the server host empty to find the server via mDNS (`_bleloc._udp`), or enter a host name or IP address and the UDP port (default 47900).
5. Save. The node restarts, connects to the WLAN and registers with the server.

The node key is optional at first: without it the node joins the WLAN and serves its web page at `http://bleloc-xxxxxx.local/`, but neither scans nor sends until the key is entered.

**IoT VLAN:** mDNS does not cross VLAN boundaries unless the network runs an mDNS reflector. If the nodes sit in a different VLAN than the server, enter the server address in step 4.

**Ethernet (`esp32poe`):** the page has no WLAN fields. The board takes its address via DHCP and opens the hotspot only while it has no node key or no Ethernet link.

## Web UI

Every node serves a web page on port 80, in the LAN at `http://bleloc-xxxxxx.local/` and on the hotspot at `http://192.168.4.1/`. The page shows the status (firmware, uptime, WLAN signal, IP address, hotspot, server session, BLE counters, memory) and edits these settings:

| Setting | Note |
| --- | --- |
| WLAN name and password | empty password field keeps the stored password |
| Server host and UDP port | empty host: discovery via mDNS |
| Node key | write-only; the page shows only a fingerprint (first 4 bytes of its SHA-256). The key signs every frame with HMAC-SHA256; the frames are not encrypted |
| Node name | shown in the page title and the mDNS instance name |
| Admin password | required at first setup, 8 to 63 characters; stored as PBKDF2-HMAC-SHA256 with a random salt |
| Hotspot password | WPA2, 8 to 63 characters; follows the admin password until it gets its own value |

Saving restarts the node. Once an admin password exists, every page needs a login. The session cookie expires after 30 minutes without a request; after 5 wrong passwords the login locks for 30 seconds. Form posts from other sites are rejected (`Origin` check, `SameSite=Strict` cookie). The page also offers *Restart* and *Factory reset*.

`POST /api/adopt` (form fields `key`, `server_host`, `server_port`, `name`, `admin`) hands the node key to a node that has neither a key nor an admin password; Home Assistant uses it after the discovery. Afterwards the endpoint answers 403.

For scripts, `GET /api/status` returns the status as JSON and `GET /api/scan` the nearby networks. With an admin password, log in first: `curl -c jar -d password=... http://bleloc-xxxxxx.local/login`, then `curl -b jar http://bleloc-xxxxxx.local/api/status`.

**Fallback hotspot:** if the node has no uplink for 60 seconds, for example after a WLAN password change, it opens the hotspot `BLE-Loc-XXXXXX` in addition to its station interface. The hotspot uses the hotspot password (WPA2); it is open only while no admin password exists. The station keeps reconnecting in the background, while a client uses the hotspot only once per minute, because every attempt briefly moves the radio off the hotspot channel. Once the uplink is back and no client has used the hotspot for 60 seconds, it closes again. While the hotspot is open, a captive DNS server answers all name queries of hotspot clients with the node's address, so phones open the page by themselves.

The page runs over plain HTTP. Anyone who can sniff the WLAN sees the admin password at login; use a separate IoT WLAN where that matters.

## Operation

| Situation | Plain LED | RGB LED |
| --- | --- | --- |
| Button held during boot (factory reset pending) | fast blinking | fast blinking, red |
| Hotspot open | double flash every 1.5 seconds | double flash, amber |
| Waiting for network or server | short flash every second | short flash, blue |
| Connected to the server | off; on if the server sets `led_enabled` | off; dim green if the server sets `led_enabled` |
| *Identify* (button in Home Assistant, server web UI or Improv) | blinks at 5 Hz for the requested time | blinks white at 5 Hz |

**Factory reset:** hold the button while powering the node, and keep it pressed for 5 seconds, or use *Factory reset* on the web page. The node erases the WLAN credentials, the node key, the passwords and the stored configuration and opens the open setup hotspot. The boot counter survives the reset, because the server uses it for replay protection. The button reset is also the way back when the admin password is lost.

**Enrollment of phones:** the web UI starts enrollment on a node. The node then appears as a Bluetooth keyboard named `BLE-Loc Enroll` (or the name the server sends) for 120 seconds. Pair the phone with it in the Bluetooth settings. During pairing the phone hands over its Identity Resolving Key (IRK); the node sends it to the server and disconnects. The phone may keep the pairing entry; it can be removed afterwards.

**Firmware update:** the server sends a URL and the SHA-256 of the image. The node downloads the image (HTTP or HTTPS) into the inactive slot, checks the SHA-256 and only then switches the boot partition. A new image must reach a server session within 5 minutes after boot, otherwise the node rolls back to the previous image.

## What the node sends

The node reports each advertisement once, without smoothing:

| Id | Source |
| --- | --- |
| `irk:<id>` | private address resolved with an IRK from the server configuration |
| `ibeacon:<uuid>-<major>-<minor>` | iBeacon, including the measured power as `tx_power` |
| `findmy:<address>` | Apple Find My advertisement, with status byte and key fragment |
| `fmdn:<address>`, `smarttag:<address>`, `tile:<address>`, `dult:<address>` | Google Find Hub, Samsung SmartTag, Tile or other DULT tracker with a private address, always reported |
| `mac:<address>` | public or static random address |
| `rpa:<address>` | unresolved private address, only if the server enables it |

For location trackers the node also reports the network, whether the tracker is away from its owner, and its address, whatever the id (see "Location trackers" in [docs/protocol.md](../docs/protocol.md)). On the server's `TRACKER_SOUND` command the node connects to the tracker and makes it play its sound; the result appears in the next heartbeat.

Measurements are sent after at most `flush_interval_ms` (default 50 ms), or earlier when a frame reaches 32 entries or 1200 bytes. A heartbeat follows every `heartbeat_interval_s` (default 10 s). The server controls these values and the IRK list through the `CONFIG` message; the node stores the last configuration in NVS.

## Tests

The protocol core in [lib/bleloc_core](lib/bleloc_core) has no ESP-IDF dependencies and runs on the host:

```sh
pio test -e native
```

The tests cover SHA-256, Improv packet framing, PBKDF2-HMAC-SHA256 (RFC 7914 vectors), form, cookie and host parsing of the web UI, HMAC-SHA256 (RFC 4231) and AES-128 (FIPS 197), the address resolution function `ah` with the Bluetooth specification sample, the frame and config hash test vectors from [docs/protocol.md](../docs/protocol.md), device id derivation for iBeacon, Find My, location trackers, public, static and private addresses, the retry schedule, replay protection and the size limits of a `MEASUREMENTS` frame. The host build uses a portable crypto implementation ([crypto_portable.cpp](lib/bleloc_core/src/crypto_portable.cpp)); the firmware uses mbedtls with hardware acceleration ([crypto_mbedtls.cpp](src/crypto_mbedtls.cpp)).

### Web UI self-test on a node

The self-test sends HTTP requests to the node's own web server over the loopback interface. It runs only in a development build and needs an unprovisioned node; it saves test settings with a WLAN that does not exist, checks the login and the WPA2 fallback hotspot, and finally factory-resets the node.

```sh
PLATFORMIO_BUILD_FLAGS=-DBLELOC_WEBUI_SELFTEST=1 pio run -e nanoc6 -t upload
pio device monitor -e nanoc6        # look for "SELFTEST PASS" and "FAIL" lines
pio run -e nanoc6 -t upload         # flash the normal firmware afterwards
```

## Source layout

| Path | Content |
| --- | --- |
| [src/main.cpp](src/main.cpp) | start-up, factory reset |
| [src/network.cpp](src/network.cpp) | WLAN with reconnect, Ethernet for the ESP32-POE, fallback hotspot, captive DNS, mDNS |
| [src/webui.cpp](src/webui.cpp) | web UI: status, settings, login, adoption endpoint, captive portal redirect, mDNS node announcement |
| [src/improv_ble.cpp](src/improv_ble.cpp) | BLE setup (Improv Wi-Fi protocol) for nodes without WLAN credentials |
| [src/webui_selftest.cpp](src/webui_selftest.cpp) | on-device test of the web UI (development builds only, see below) |
| [src/ble_scanner.cpp](src/ble_scanner.cpp) | NimBLE host, passive scan, calibration iBeacon |
| [src/enroll.cpp](src/enroll.cpp) | HID-over-GATT peripheral for IRK enrollment |
| [src/transport.cpp](src/transport.cpp) | UDP link: discovery, session, frames, commands |
| [src/settings.cpp](src/settings.cpp), [src/config_store.cpp](src/config_store.cpp) | server configuration and NVS storage |
| [src/ota.cpp](src/ota.cpp) | firmware update with SHA-256 check and rollback |
| [lib/bleloc_core](lib/bleloc_core) | framing, HMAC, IRK resolution, device ids, retries (host-testable) |

## Known limits

- The firmware builds for all seven boards. On a Waveshare ESP32-C6-LCD-1.47 (then still with the `nanoc6` build), the hotspot, web UI, login, settings storage, WLAN scan and fallback hotspot passed the self-test, and the BLE setup passed a test with a Bluetooth client on a Mac (discovery, device info, identify, WLAN scan, rejected packets, failed WLAN connection). Joining the hotspot from a phone, radio behaviour with a real server, enrollment with iOS and Android, Ethernet and OTA still need a test on real hardware.
- WLAN and Bluetooth share one antenna. While the node transmits, it misses advertisements. The `esp32poe` board avoids this with Ethernet.

## License

Apache-2.0, see the SPDX headers in the source files.
