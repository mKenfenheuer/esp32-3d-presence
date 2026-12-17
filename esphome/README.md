# BLE-Loc as an ESPHome component

The `bleloc` component turns an ESP32 that already runs ESPHome into a BLE-Loc node. The device keeps its other tasks (sensors, lights, Bluetooth proxy) and also reports the Bluetooth advertisements it receives to the BLE-Loc server. It speaks the same signed UDP protocol as the BLE-Loc firmware ([docs/protocol.md](../docs/protocol.md)), so the server locates devices with ESPHome nodes and firmware nodes alike.

## Requirements

- An ESP32 board with Bluetooth (ESP32, C3, C6, S3) on ESPHome 2026.12 or newer.
- The BLE-Loc app or server 0.6.0 or newer.
- `esp32_ble_tracker` in the configuration. The component listens to its scan results and runs next to `bluetooth_proxy` and other BLE sensors.

## Configuration

Add this to the YAML of the device:

```yaml
external_components:
  - source: github://mKenfenheuer/esp32-3d-presence@v0.6.0
    components: [bleloc]
    refresh: 1d

esp32_ble_tracker:
  scan_parameters:
    active: false
    interval: 320ms
    window: 300ms

bleloc:
```

That is all. After the upload the device announces itself on the network and waits for its key. Then adopt it, as you would a BLE-Loc node:

- **BLE-Loc web UI:** the live map shows the hint *neue(r) Knoten im Netzwerk gefunden*, and the page *Knoten* lists it under *Knoten hinzufügen*. Choose *Übernehmen*.
- **Home Assistant:** the BLE-Loc integration reports a discovered node under *Settings → Devices & services*; confirm it.

The server hands over the key and its address. The device stores both in flash and connects without a restart. Place it on the map afterwards, like any other node.

The scan window decides how much the node hears. With Wi-Fi on the same radio, ESPHome recommends a window a little shorter than the interval, as above. A longer window improves the location, a shorter one leaves more air time for Wi-Fi.

## Options

```yaml
bleloc:
  key: !secret bleloc_key        # node key from BLE-Loc instead of an adoption
  server: 192.168.1.10:47900     # server address; default: from the adoption or via mDNS
  name: Wohnzimmer               # node name in BLE-Loc; default: friendly_name of the device
  adoption: true                 # false: no adoption API on port 80
  on_identify:                   # runs when you press "Identifizieren" in BLE-Loc
    - light.turn_on:
        id: status_led
        flash_length: !lambda "return seconds * 1000;"
```

- **key:** 64 hex characters. With a key in the YAML the node never accepts an adoption. Create the node in BLE-Loc under *Knoten → Knoten hinzufügen → Erweitert: Knoten per ID anlegen* with the node id the ESPHome log prints (`Node id`, the MAC address), and copy the key it shows.
- **server:** host or `host:port`. Without it the node uses the address from the adoption, or looks for `_bleloc._udp` via mDNS.
- **adoption:** the adoption uses `GET /api/status` and `POST /api/adopt` on the ESPHome web server port. It needs no `web_server:` entry; the component starts the HTTP server itself. Requests from browsers (with an `Origin` header) are refused.
- **on_identify:** the variable `seconds` holds the duration the server asks for. Without `on_identify` the server reports that the node cannot identify itself.

To adopt the node again, for example after you deleted it in BLE-Loc, add a button with the `bleloc.reset` action:

```yaml
button:
  - platform: template
    name: BLE-Loc zurücksetzen
    entity_category: config
    on_press:
      - bleloc.reset:
```

## What an ESPHome node does not do

ESPHome owns the Bluetooth stack of the device, so the component only listens. These functions stay with nodes that run the BLE-Loc firmware:

- Pairing a phone with the node (*Gerät hinzufügen* with pairing) and reading its IRK. The server picks a firmware node for that.
- Making a tracker play its sound.
- Sending the node's own iBeacon for the calibration between nodes.
- Firmware updates from BLE-Loc. Update the device with ESPHome.

Phones and watches with a known IRK, iBeacons, Find My devices and trackers are located with ESPHome nodes in full.

## In Home Assistant

The BLE-Loc integration creates the node device with its signal sensors, as for every node, with the model *ESPHome node* and the ESPHome version. It carries the MAC address of the ESPHome device, so both entries describe the same hardware.

## Development

The component carries copies of the protocol core from `firmware/lib/bleloc_core`, the nanopb runtime and the generated protocol code, because ESPHome only compiles files in the component folder. After a change there:

```sh
cd firmware && pio test -e native
python ../esphome/sync_sources.py
```

CI checks with `sync_sources.py --check` that the copies are current and builds [examples/bleloc-node.yaml](examples/bleloc-node.yaml).
