# BLE-Loc

BLE-Loc locates Bluetooth devices in the house per room and, with enough nodes, as a position in the floor plan. ESP32 nodes in every room receive Bluetooth advertisements and send the raw signal strength (RSSI) via UDP to the BLE-Loc server. The server filters the values, assigns a room and estimates the position. This app runs the server inside Home Assistant; the BLE-Loc integration creates the entities.

## Installation

1. Add the repository under **Settings → Apps → App store → ⋮ → Repositories** with the URL of this Git repository.
2. Install **BLE-Loc** and start it.
3. Open the web UI with **Open web UI** or from the sidebar entry **BLE-Loc**.
4. Install the integration: in HACS add this repository as a custom repository of type *Integration* and install **BLE-Loc**, or copy `custom_components/bleloc` into the `custom_components` folder of the Home Assistant configuration. Restart Home Assistant.
5. Home Assistant shows **BLE-Loc** under **Settings → Devices & services → Discovered**. Confirm it. The app provides host, port and API key itself, so no input is needed.

## Network

The app uses the host network. This has two reasons:

- The nodes send their measurements to **UDP port 47900** on the Home Assistant host. With a firewall between the IoT VLAN and Home Assistant, allow exactly this port from the nodes to the host.
- The server announces itself via mDNS as `_bleloc._udp.local` (for the nodes) and `_bleloc._tcp.local` (for Home Assistant and browsers). mDNS does not cross VLAN borders without an mDNS reflector. In that case, enter the server address on the web page of each node (`http://bleloc-xxxxxx.local/`).

The web UI is available through ingress without extra configuration. It also listens on **HTTP port 8080** of the host, which the integration and external clients use.

## Options

| Option | Default | Meaning |
| --- | --- | --- |
| `log_level` | `info` | Detail of the server log: `trace`, `debug`, `info`, `warning` or `error`. |
| `http_port` | `8080` | Port of the web UI and the API on the host network. Ingress always uses port 8080; keep the default if you use the sidebar panel. |
| `udp_port` | `47900` | Port for the node protocol. Nodes find it via mDNS; nodes with a fixed address need the same port. |
| `history_retention_days` | `30` | Days the server keeps the room history of each device. |
| `server_name` | `BLE-Loc` | Name in the web UI and in Home Assistant. |

The server stores its SQLite database in the app's data folder. Home Assistant backups include it.

## Home Assistant integration

The integration connects to the server's WebSocket API and receives every change as a push message, usually within 100 ms. It creates these entities:

| Entity | Per | Content |
| --- | --- | --- |
| `device_tracker.<device>` | device | `home` or `not_home`; assign it to a person under **Settings → People** |
| `sensor.<device>_room` | device | current room; attributes `x`, `y`, `z` in metres, `uncertainty`, `confidence`, `last_seen`, `room_id`, `ha_area_id`, `floor_id` |
| `sensor.<device>_floor` | device | current floor, for example `EG`, `OG` or `Garten` |
| `binary_sensor.<room>_occupied` | room | on while at least one person is in the room |
| `sensor.<room>_persons` | room | number of persons in the room |
| `binary_sensor.<node>_online` | node | connection state of the node (diagnostic) |

Each room in the BLE-Loc web UI can carry the id of a Home Assistant area. The integration then puts the room device into this area once, unless the device already has an area. A manual assignment in Home Assistant therefore always wins.

If the connection to the server drops, all entities become unavailable. The integration reconnects after 1 s, 2 s, 4 s and so on, at most every 60 s. If the server rejects the API key, Home Assistant asks for a new one.

**Without the app:** the integration also works with a standalone server, for example a Docker container on Proxmox. Home Assistant finds it via Zeroconf, or you add it under **Settings → Devices & services → Add integration → BLE-Loc** with host, port and an API key. Create the key in the web UI under **Settings → API keys**.

**Example automation:** turn on the kitchen light when a person enters the kitchen.

```yaml
triggers:
  - trigger: state
    entity_id: binary_sensor.kuche_occupied
    to: "on"
actions:
  - action: light.turn_on
    target:
      area_id: kuche
```

## Troubleshooting

- **Node stays offline:** check that UDP 47900 reaches the Home Assistant host and that the node key matches the key shown in the web UI.
- **Integration not discovered:** check the app log for the line about the Supervisor discovery. Without it, add the integration manually with host `127.0.0.1`, port `8080` and an API key from the web UI.
- **Entities unavailable:** the app is stopped or restarting. The integration reconnects automatically.
