# Changelog

## 0.2.0

- Nodes can be added from Home Assistant: the BLE-Loc integration finds new nodes via Bluetooth (setup of the WLAN) or mDNS and adopts them. The server offers `POST /api/v1/nodes/{id}/adopt` for this.
- Requires node firmware 0.2.0 for the Bluetooth setup and the adoption.

## 0.1.0

- First release of the BLE-Loc app: server with web UI via ingress, UDP receiver for the ESP32 nodes on port 47900, mDNS announcement and Supervisor discovery for the BLE-Loc integration.
