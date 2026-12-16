# Changelog

## 0.2.2

- *Identify* for nodes: the BLE-Loc integration adds an *Identify* button to every node, and the server offers `POST /api/v1/nodes/{id}/identify`. The node blinks its status LED, white on boards with an RGB LED.
- Node firmware 0.2.1 supports the Seeed XIAO ESP32S3 and the Waveshare ESP32-C6-LCD-1.47 and drives the RGB LEDs of the Atom S3 Lite and the ESP32-C3-DevKitM-1.
- Pairing a phone at a node: the node now advertises its name in the main advertising packet and offers the Device Information and Battery services, as phones expect from a Bluetooth keyboard.
- Home Assistant no longer shows a second setup card for a node that it has just adopted.

## 0.2.0

- Nodes can be added from Home Assistant: the BLE-Loc integration finds new nodes via Bluetooth (setup of the WLAN) or mDNS and adopts them. The server offers `POST /api/v1/nodes/{id}/adopt` for this.
- Requires node firmware 0.2.0 for the Bluetooth setup and the adoption.

## 0.1.0

- First release of the BLE-Loc app: server with web UI via ingress, UDP receiver for the ESP32 nodes on port 47900, mDNS announcement and Supervisor discovery for the BLE-Loc integration.
