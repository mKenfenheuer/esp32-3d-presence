# BLE-Loc

BLE-Loc locates Bluetooth devices in a house per room and as a position in the floor plan. ESP32 nodes receive the advertisements of phones, watches and tags and send the raw RSSI values over signed UDP to a central server. The server filters the values, estimates position, room and floor with a particle filter and publishes the results to its web UI and to Home Assistant.

The design and its reasoning are in [Design-Dokument BLE-Raumortung auf Basis von ESPresense.md](Design-Dokument%20BLE-Raumortung%20auf%20Basis%20von%20ESPresense.md). The firmware is a clean-room implementation and contains no ESPresense code.

## Components

| Folder | Content | Technology |
| --- | --- | --- |
| [firmware/](firmware/) | node firmware for M5Stack NanoC6 and Atom S3 Lite, Seeed XIAO ESP32S3, Waveshare ESP32-S3-Zero and ESP32-C6-LCD-1.47, ESP32-C3 and Olimex ESP32-POE | PlatformIO, ESP-IDF 5.5, NimBLE, nanopb |
| [esphome/](esphome/) | ESPHome component `bleloc`: an existing ESPHome device reports to BLE-Loc as a node | ESPHome 2026.12, `esp32_ble_tracker` |
| [server/](server/) | server with localisation engine, web UI, REST/WebSocket API, simulator | .NET 10, ASP.NET Core MVC, Tailwind CSS, SignalR, EF Core with SQLite |
| [ha-app/](ha-app/) | Home Assistant app (formerly add-on) that runs the server | Supervisor app on top of the server image |
| [custom_components/bleloc/](custom_components/bleloc/) | Home Assistant integration with device trackers, room and floor sensors, occupancy | Python, `local_push` over WebSocket |
| [proto/](proto/) | Protocol Buffers schema shared by firmware and server | proto3 |
| [docs/](docs/) | [node protocol](docs/protocol.md) and [external API](docs/api.md) | |

```
BLE devices ──advertisements──▶ ESP32 nodes ──signed UDP 47900──▶ server ──SignalR──▶ web UI
                                                                      └──WebSocket/REST──▶ Home Assistant
```

## Quick start with the simulated demo house

The demo runs the server together with 22 virtual nodes and five moving devices in a two-storey house with garden. No hardware is needed.

**With Docker:**

```sh
BLELOC_SEED_SCENARIO=/app/scenarios/demo-house.json docker compose --profile demo up -d --build
```

Open http://localhost:8080, create the administrator account and watch the live map.

**With the .NET SDK and Node.js 22:**

```sh
cd server/src/BleLoc.Server
dotnet run --launch-profile demo
```

## Installation for real nodes

1. **Server:** either install the Home Assistant app (next section) or run the container with `docker compose up -d`. For mDNS discovery of the server by the nodes, run the container with `network_mode: host`; otherwise enter the server address on the web page of each node.
2. **Floor plan:** in the web UI under *Grundriss*, create the floors, upload a plan image, set the scale and draw rooms, walls and the stairs zone. All floors share one coordinate system.
3. **Nodes:** flash the firmware ([firmware/README.md](firmware/README.md)). With Home Assistant, the node appears as a discovered device; Home Assistant sends it Wi-Fi settings and key (next section). Without Home Assistant, add each node under *Knoten*, join the node's setup hotspot `BLE-Loc-XXXXXX` and enter WLAN data, the shown node key and an admin password on its web page. Then place the node in the floor plan. An ESP32 that already runs ESPHome can join as a node with the [ESPHome component](esphome/README.md).
4. **Devices:** under *Geräte*, add phones by enrollment at a node or by IRK, tags by address and Find My tags by teaching them at a node.
5. **Calibration:** run the node calibration, measure the reference RSSI of each device at 1 m and record a radio map per room under *Kalibrierung*.

## Home Assistant

This repository is an app repository and a Marketplace (formerly HACS) repository at the same time.

[![Add app repository](https://my.home-assistant.io/badges/supervisor_add_addon_repository.svg)](https://my.home-assistant.io/redirect/supervisor_add_addon_repository/?repository_url=https%3A%2F%2Fgithub.com%2FmKenfenheuer%2Fesp32-3d-presence)
[![Open in the Marketplace](https://my.home-assistant.io/badges/hacs_repository.svg)](https://my.home-assistant.io/redirect/hacs_repository/?owner=mKenfenheuer&repository=esp32-3d-presence&category=integration)

**App:** add `https://github.com/mKenfenheuer/esp32-3d-presence` under *Settings → Apps → App store → ⋮ → Repositories* and install *BLE-Loc*. The app uses the host network (UDP 47900 and mDNS), opens the web UI through ingress and announces itself to Home Assistant. Details: [ha-app/DOCS.md](ha-app/DOCS.md).

**Integration:** in the Marketplace (formerly HACS), add `https://github.com/mKenfenheuer/esp32-3d-presence` as a custom repository of type *Integration*, download *BLE-Loc* and restart Home Assistant. Copying `custom_components/bleloc` into the configuration folder works as well. With the app, Home Assistant offers the integration automatically. For a standalone server, Home Assistant finds it through Zeroconf and asks for an API key from *Einstellungen → API-Schlüssel*.

**Nodes:** Home Assistant sets up and adopts new nodes, similar to Shelly devices:

1. A new node without Wi-Fi advertises itself over Bluetooth and appears as *BLE-Loc node XXXXXX* under *Settings → Devices & services → Discovered*. Home Assistant needs a Bluetooth adapter or proxy within range.
2. Open it and enter the Wi-Fi settings and, for the first node, an admin password for the node web UI. Home Assistant stores both for the next node.
3. Home Assistant sends the Wi-Fi settings over Bluetooth (Improv Wi-Fi protocol), registers the node with the server ([`POST /api/v1/nodes/{id}/adopt`](docs/api.md#adopt-a-node)) and sends key, server address and password to the node over HTTP. The node restarts and connects to the server.

A node that already has Wi-Fi, for example from an Improv Wi-Fi app, announces itself via mDNS as `_bleloc-node._tcp.local` and is offered the same way. Details: [ha-app/DOCS.md](ha-app/DOCS.md#adding-nodes).

**Digital Twin:** with the [Digital Twin](https://github.com/mKenfenheuer/ha-digital-twin) integration loaded, its layout provides the floor plans, and Digital Twin shows the located devices live. Details: [ha-app/DOCS.md](ha-app/DOCS.md#digital-twin).

Entities per device: `device_tracker`, room sensor with x/y/z, uncertainty and confidence as attributes, floor sensor. Per room: occupancy and number of persons. Per node: connectivity.

## Tests

| Area | Command | Content |
| --- | --- | --- |
| Server | `cd server && dotnet test tests/BleLoc.Tests` | protocol test vectors, algorithms, accuracy and latency with the simulator, UDP and API integration |
| Web UI | `cd server && dotnet test tests/BleLoc.UiTests` | Playwright scenarios from the design document |
| Firmware | `cd firmware && pio test -e native` | crypto, framing, IRK resolution, device ids, retries, replay protection |
| Integration | `python -m pytest -c tests_ha/pytest.ini tests_ha` | config flows including node setup over Bluetooth and mDNS, entities, reconnect; optional end-to-end run against a live server |

**Accuracy in the simulator** (demo house, 240 s, all devices): median error 0.58 m, 90th percentile 1.48 m, correct floor in 99 % and correct room in 87 % of the updates, latency from advertisement to estimate 30 ms median and 132 ms at the 95th percentile. The radio map lowers the median error of a stationary tag from 0.44 m to 0.37 m. The tests fail when these values get worse.

These numbers show that the algorithms work as intended; they do not predict the accuracy in the house. The simulator uses the same log-distance model that the server assumes, so real multipath, body shadowing and irregular phone advertising will produce larger errors. The design document expects about 1 m for tags and 1.5–2 m for phones with three to four nodes per room and a radio map; the field test with real nodes has to confirm this.

## Status

| Part | State |
| --- | --- |
| Firmware | builds for all four boards, host tests pass; hotspot, web UI and fallback tested on a NanoC6 with an on-device self-test |
| Server | engine, UDP protocol, API, calibration, history and simulator tested; Docker image and compose demo run with 22 simulated nodes |
| Web UI | all pages implemented, 18 Playwright scenarios pass (desktop and mobile) |
| Home Assistant app | installed and running on Home Assistant OS 18.4 (amd64) |
| Integration | tested with Home Assistant 2026.10 against a fake and the real server |
| CI | GitHub Actions: [tests](.github/workflows/ci.yml) and [server image](.github/workflows/image.yml); [.gitlab-ci.yml](.gitlab-ci.yml) for a GitLab mirror |

Open points from the design document remain open: the number of rooms that need metre accuracy, the list of devices to track, and the floor plan source.

## License

Apache-2.0, see [LICENSE](LICENSE) and [NOTICE](NOTICE).
