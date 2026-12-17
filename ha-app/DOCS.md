# BLE-Loc

BLE-Loc locates Bluetooth devices in the house per room and, with enough nodes, as a position in the floor plan. ESP32 nodes in every room receive Bluetooth advertisements and send the raw signal strength (RSSI) via UDP to the BLE-Loc server. The server filters the values, assigns a room and estimates the position. This app runs the server inside Home Assistant; the BLE-Loc integration creates the entities.

## Installation

1. Add the repository under **Settings → Apps → App store → ⋮ → Repositories** with the URL of this Git repository.
2. Install **BLE-Loc** and start it.
3. Open BLE-Loc from the sidebar entry **BLE-Loc**. It is the app's web UI through ingress: the home screen shows the live map with devices, nodes and trackers, the other tabs manage floor plan, nodes, devices, calibration and settings. On a phone the Companion app shows the same pages in a mobile layout.
4. Install the integration: in the Marketplace (formerly HACS) add this repository as a custom repository of type *Integration* and install **BLE-Loc**, or copy `custom_components/bleloc` into the `custom_components` folder of the Home Assistant configuration. Restart Home Assistant.
5. Home Assistant shows **BLE-Loc** under **Settings → Devices & services → Discovered**. Confirm it. The app provides host, port and API key itself, so no input is needed.

## Adding nodes

Home Assistant sets up and adopts new nodes, similar to Shelly devices. The BLE-Loc integration must be set up first. A new node without Wi-Fi advertises itself over Bluetooth; a node with Wi-Fi but without a key announces itself in the network.

**With Bluetooth in Home Assistant** (a local adapter or a Bluetooth proxy near the node):

1. Flash the firmware and power the node.
2. Home Assistant shows **BLE-Loc node XXXXXX** under **Settings → Devices & services → Discovered**, where `XXXXXX` are the last six characters of the node id.
3. Open it. With several BLE-Loc servers, choose one. Enter the Wi-Fi network and password, an optional name and, for the first node, an admin password for the web UI of the nodes.
4. Home Assistant sends the Wi-Fi settings to the node over Bluetooth, waits until the node is in the network, registers it with the server and sends it key, server address and admin password. The node restarts and appears under **Knoten** in the web UI within a minute. Place it in the floor plan there.

Home Assistant stores the admin password and the Wi-Fi settings in the server entry and offers them for the next node, so further nodes need only a confirmation. The node supports 2.4 GHz networks only.

**Without Bluetooth in Home Assistant:** give the node Wi-Fi with an Improv Wi-Fi app on a phone near the node. The node then announces itself via mDNS, and Home Assistant shows **BLE-Loc node XXXXXX** as above. Open it and enter an optional name and, for the first node, the admin password.

Home Assistant sends the key once over plain HTTP in the local network. Nodes that already have a key or an admin password reject the adoption; use **Factory reset** on the node's web page to adopt such a node again. To skip a node, choose **Ignore** on its discovery card.

**ESPHome devices:** an ESP32 that already runs ESPHome becomes a node with the `bleloc` component, see [esphome/README.md](https://github.com/mKenfenheuer/esp32-3d-presence/blob/main/esphome/README.md). After the upload it appears as **BLE-Loc node XXXXXX** like a node with Wi-Fi; confirm it there or choose *Übernehmen* under **Knoten** in the web UI. ESPHome nodes only listen: pairing, tracker sounds and firmware updates stay with BLE-Loc firmware nodes.

**Placing a new node:** a node that is not on the map yet gets a suggested position after a few minutes. The server works it out from what the node hears: the beacons of the placed nodes and the phones and other devices whose position it already knows. A dashed marker shows the suggestion on the map; *Vorschlag übernehmen* in the node's details puts the node there. If the node's device has an area in Home Assistant (the BLE-Loc node device or the ESPHome device), the suggestion starts in the room with that area and stays there unless the radio data clearly says otherwise. Check the position afterwards and drag the node if it hangs elsewhere; a wrong node position spoils the locations of all devices near it.

**Without Home Assistant:** join the node's setup hotspot `BLE-Loc-XXXXXX` and enter Wi-Fi data, the key from **Knoten → Add** in the web UI and an admin password on its web page.

## Network

The app uses the host network. This has two reasons:

- The nodes send their measurements to **UDP port 47900** on the Home Assistant host. With a firewall between the IoT VLAN and Home Assistant, allow exactly this port from the nodes to the host.
- The server announces itself via mDNS as `_bleloc._udp.local` (for the nodes) and `_bleloc._tcp.local` (for Home Assistant and browsers). mDNS does not cross VLAN borders without an mDNS reflector. In that case, enter the server address on the web page of each node (`http://bleloc-xxxxxx.local/`).
- Unadopted nodes announce `_bleloc-node._tcp.local`. For the adoption, Home Assistant connects to **TCP port 80** of the node and sends it the address of the Home Assistant host as server address.

The web UI is available through ingress without extra configuration. It also listens on **HTTP port 8080** of the host, which the integration and external clients use.

## Options

| Option | Default | Meaning |
| --- | --- | --- |
| `log_level` | `info` | Detail of the server log: `trace`, `debug`, `info`, `warning` or `error`. |
| `http_port` | `8080` | Port of the web UI and the API on the host network. Ingress always uses port 8080; keep the default. |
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

## Digital Twin

With the [Digital Twin](https://github.com/mKenfenheuer/ha-digital-twin) integration loaded, its layout becomes the source of truth for the floor plans. The BLE-Loc integration sends the levels to the server at start and after every save in Digital Twin:

- Every storey with walls or rooms becomes a BLE-Loc floor. Levels of kind *garden* and *roof* stay out; levels within 50 cm of the same elevation form one storey.
- Rooms keep their Home Assistant area, walls their thickness. Doors leave a gap in the wall, windows count as 2 dB, walls up to 12 cm as 3 dB, up to 20 cm as 5 dB and thicker walls as 9 dB. Stairs and openings become stair zones.
- The live map draws the Digital Twin plan per floor with walls, doors, windows, stairs and furniture, and shows only BLE-Loc devices, nodes and trackers on top.
- The floor plan editor becomes read-only. Nodes of a replaced floor move into the room with the same area, at the same relative position; check them under **Knoten** after the first import.

In the other direction, Digital Twin shows the located BLE-Loc devices in its 2D and 3D views through the WebSocket command `bleloc/twin/subscribe`. Positions go there at most twice a second and do not pass through entity attributes, so the recorder stores nothing extra.

## Troubleshooting

- **Node stays offline:** check that UDP 47900 reaches the Home Assistant host and that the node key matches the key shown in the web UI.
- **Node not discovered:** a node without Wi-Fi needs a Bluetooth adapter or proxy within range of Home Assistant. A node with Wi-Fi must be in the same network as Home Assistant or behind an mDNS reflector. If you opened the discovery before setting up the integration, restart the node to be offered again.
- **Node cannot join the Wi-Fi:** check network name and password; the node supports 2.4 GHz only. Home Assistant shows the form again for a correction.
- **Integration not discovered:** check the app log for the line about the Supervisor discovery. Without it, add the integration manually with host `127.0.0.1`, port `8080` and an API key from the web UI.
- **Entities unavailable:** the app is stopped or restarting. The integration reconnects automatically.
