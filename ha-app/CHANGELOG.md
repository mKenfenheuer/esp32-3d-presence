# Changelog

## 0.7.4

- The Home Assistant integration finds the ESPHome device of a node with `async_get_devices`. 0.7.3 used `async_get_device`, which Home Assistant 2026.12 also reports as deprecated because MAC addresses are no longer unique across integrations; it stops working in 2027.8.
- No changes to the server or the node firmware.

## 0.7.3

- Rooms switch less often by mistake. A phone lying in the living room near the wall to the utility room flipped between the two rooms ten times in seven minutes, each time with 62 to 79 % of the particle mass for the wrong room. A new room now needs more than 70 % for 4 s (before: 60 % for 0.5 s); a clear lead of 85 % still switches after half a second, so walking through a door shows up at once. Settings that still carried the old defaults move to the new ones; values chosen on purpose stay. The hold time on the settings page goes up to 30 s.
- Room and floor of a device always agree. The floor followed the position at once while the room waited for its hold time, so the history showed an upstairs room on the ground floor for a few seconds and split stays in two.
- The history writes much less to disk. Position samples went to SQLite one transaction per device and second; on the test installation that added up to 1.7 GB of writes. Now samples are collected and written every 10 s, and a device that does not move stores one sample every 30 s instead of every second.
- AirPods and other Apple devices that change address without a pause stay one tracker. Before, every address change every 15 minutes created a new entry: AirPods alone took 60 of the 500 places in the tracker list within a day. A new address now joins the tracker whose old address fell silent within a few seconds of it, at a node that heard both at a similar level, once the old one has stayed silent for 10 s. Two trackers side by side stay apart.
- The live map warns about nodes with weak Wi-Fi (below −85 dBm): a hint above the map, an orange status dot, a chip and an explanation in the node's details. Nodes this weak drop out now and then, as the bedroom node at −94 dBm did. The offline hint names the node when only one is offline.
- The Home Assistant integration looks up ESPHome devices by MAC address instead of walking the device registry as a mapping, which Home Assistant 2027.9 removes.
- No new node firmware; the nodes stay on 0.4.1.

## 0.7.2

- Devices weigh less in the position suggestion for a new node. A device without calibrated reference level was trusted like a node: one MacBook that the new node received strongly pulled the suggestion for a node in the bedroom into the hallway. Now the uncertainty of the device's reference level enters every one of its measurements, and many spots of one device count no more than the device as a whole. In a test with two such devices, the error drops from 2.5 m to 0.6 m.
- Saving no longer fails with "The page is outdated, reload it." when the page's security token has gone stale, for example after the Companion app was in the background and dropped its session cookie. The page fetches a fresh token and repeats the request once. This affected placing nodes on the live map and every other change from the web UI.
- The suggestion names placed nodes that are offline, because they neither send nor hear beacons and the suggestion is coarser without them.
- Node firmware 0.4.1: a node without setup confirms new firmware at once. A node that moved from ESPHome to the BLE-Loc firmware over the air would otherwise fall back to ESPHome at the first restart after setup. Existing nodes can update but need not.

## 0.7.1

- The position suggestion lists the five placed nodes the new node hears best, with their level, so a wrong suggestion can be traced. `GET /api/v1/placement` returns all signals behind a suggestion as `signals`.
- Nodes that are not on the map keep their name after a server restart. Before, the web UI and Home Assistant showed their id until the next rename.
- No new node firmware; the nodes stay on 0.4.0.

## 0.7.0

- Position suggestions for new nodes: for a node that is not on the map, the server works out where it hangs from the beacons of the placed nodes, from the devices whose position it already knows and from what the placed nodes hear of the new node. ESPHome nodes, which only listen, get a suggestion from the devices alone. The map shows it as a dashed marker with its spread; *Vorschlag übernehmen* in the node's details or while placing puts the node there. In the demo house the suggestions land 0.5 to 0.6 m from the real position.
- The Home Assistant area of a node's device feeds into the suggestion: the BLE-Loc node device or, for ESPHome nodes, the ESPHome device with the same MAC address. With an area and no radio data yet, the suggestion is the centre of the room with that area.
- New API endpoints `GET /api/v1/placement` and `POST /api/v1/nodes/{id}/placement`; `PUT /api/v1/ha/registry` takes `node_areas`.
- Home Assistant keeps the device of a node current: name, model and firmware follow the server without a restart, for example after a node moved from the BLE-Loc firmware to ESPHome. The device info no longer uses the deprecated key assignment.
- The adoption from Home Assistant sends the request again when the node's web server answers a bare HTTP 400. That happens on weak Wi-Fi right after a node joined and showed up as "Der Knoten hat die Übernahme nicht angenommen: HTTP 400".
- No new node firmware; the nodes stay on 0.4.0.

## 0.6.0

- ESPHome component: an ESP32 that already runs ESPHome becomes a BLE-Loc node with `bleloc:` in its YAML, next to its other tasks and next to the Bluetooth proxy. It reports what `esp32_ble_tracker` receives over the same signed protocol as the BLE-Loc firmware and locates phones with a known IRK, iBeacons, Find My devices and trackers. Adopt it like a node in the web UI or in Home Assistant; a fixed key in the YAML also works. Instructions in `esphome/README.md`.
- ESPHome nodes only listen. Pairing a phone, tracker sounds, the calibration beacon and firmware updates stay with nodes that run the BLE-Loc firmware; the server picks those for these tasks. *Identifizieren* runs the `on_identify` actions of the YAML.
- The web UI shows ESPHome nodes with their ESPHome version. In Home Assistant the node device carries the model *ESPHome node* and the MAC address of the ESPHome device.
- Node firmware for the Waveshare ESP32-S3-Zero (build `waveshare-s3-zero`, RGB LED on GPIO21). The firmware itself stays 0.4.0; existing nodes need no update.

## 0.5.2

- The floor list on the live map stays open while positions update. Before, every live update rebuilt it, so it closed again and kept the old floor.
- Devices, nodes and rooms deleted in BLE-Loc also leave Home Assistant, together with their entities. Devices left over from earlier versions disappear when the integration starts. A BLE-Loc device whose object no longer exists can also be deleted on its device page.
- Deleting a node removes it from the live state at once instead of after the next server restart.
- No new node firmware; the nodes stay on 0.4.0.

## 0.5.1

- The live map has no second bar under the page header any more. Floor selection, the list button, *Bearbeiten* and *Aktualisieren* float over the map like the zoom buttons; the time of the last update shows on the refresh button.
- On phones the hint card keeps its close button in the same row, so it no longer leaves an empty line.
- No new node firmware; the nodes stay on 0.4.0.

## 0.5.0

- One web UI: the BLE-Loc page of the integration and its sidebar entry are gone. The app's web UI opens from the sidebar entry **BLE-Loc** and starts with the live map that page had: floors, devices, nodes and trackers, the details pane, placing nodes by drag and drop and adding devices by name. The other tabs stay as before. In the Companion app the page uses the mobile layout.
- Digital Twin provides the floor plans: with the Digital Twin integration loaded, the BLE-Loc integration sends its layout to the server at start and after every save. Each storey becomes a BLE-Loc floor with its rooms, Home Assistant areas, walls with their thickness, doors, windows and stairs. Gardens and roofs stay out. The floor plan editor becomes read-only while Digital Twin owns the plans.
- The live map draws the Digital Twin plan per floor, with walls, doors, windows, stairs and furniture, and only the BLE-Loc devices, nodes and trackers on top.
- Nodes of a replaced floor move into the Digital Twin room with the same area, at the same relative position. Check their positions on the map after the first import.
- New WebSocket command `bleloc/twin/subscribe` in Home Assistant: Digital Twin shows the located devices live in its 2D and 3D views. Needs a Digital Twin version with the BLE-Loc layer.
- New API endpoints: `GET`, `PUT` and `DELETE /api/v1/twin`. The web UI uses the API under `/ui/api` with its login.
- No new node firmware; the nodes stay on 0.4.0.

## 0.4.0

- Tracker section: BLE-Loc recognises AirTags and other Find My accessories, Google "Find Hub" trackers, Samsung SmartTags, Tile and trackers that follow the DULT standard of Apple and Google. The Home Assistant page has a third tab *Tracker*, the web UI a *Tracker* page. Both show whether a tracker is near its owner or separated from it, which room it is in and how long it has been in the house. Your own registered tags are marked as such.
- A foreign tracker without its owner that stays in the house longer than a set time raises a warning: a hint on the BLE-Loc page, the sensor *Fremde Tracker* and the event `bleloc_unknown_tracker` for automations. Set the time under *Einstellungen* (default 30 minutes, 0 switches it off).
- *Ton abspielen* makes a separated tracker play its sound through the nearest node, the same function the unwanted-tracking alerts of iOS and Android offer. Trackers near their owner do not offer this to strangers. Needs node firmware 0.4.0.
- When a tracker changes its address, BLE-Loc continues the tracker that vanished at the same node a moment before, so the time in the house keeps counting.
- New API endpoints: `GET /api/v1/trackers`, `GET /api/v1/trackers/{id}`, `POST /api/v1/trackers/{id}/sound`.
- Node firmware 0.4.0: tracker detection in the service data, the `TRACKER_SOUND` command and its status in the heartbeat. Update the nodes on the *Knoten* page.
- The web UI inside Home Assistant no longer leaves an empty band above its header in the Companion app on iPhone. Between 1100 and 1280 pixels the header tabs show only their icons, so all of them fit.

## 0.3.4

- *Knoten sendet Kopplungsanfrage* keeps trying when the device accepts no connection, for up to three minutes, instead of failing at the first attempt. A watch such as a Pebble accepts no other device while it is connected to a phone, and lets go only about a minute after the phone turned Bluetooth off. The waiting message says so and counts the attempts. The hints no longer send you to the watch's Bluetooth settings, which did not help.
- Watches get the watch icon when they are added: names with Watch, Uhr, Pebble, Band, Fitbit, Garmin or Amazfit, and devices from Garmin or Amazfit.
- `PATCH /api/v1/devices/{id}` changes the name or icon of a device.
- No new node firmware; the nodes stay on 0.3.3.

## 0.3.3

- *Knoten sendet Kopplungsanfrage* reports at once why a pairing failed instead of after 90 seconds. If the device accepts no connection, the message says so and explains the fix: a Pebble only accepts other devices while Settings → Bluetooth is open on the watch. A rejected pairing and an early disconnect get their own messages. Needs node firmware 0.3.3; older nodes still end after the timeout.

## 0.3.2

- The app's own web UI looks like Home Assistant, like the BLE-Loc page of the integration: Home Assistant colours in light and dark mode, an app header with tabs (a menu like the Home Assistant sidebar on narrow screens), cards, pill buttons, outlined chips and the map colours of the BLE-Loc page. Tables turn into lists on phones, so pages only scroll vertically.
- Watches that cannot start a pairing themselves, such as a Pebble: *Gerät hinzufügen* now offers both ways for every device with a changing address, *Knoten sendet Kopplungsanfrage* (the node connects and the watch shows the request) and *Gerät koppelt selbst* (Bluetooth settings of the phone). Node pairing also works for devices seen by older node firmware. The pairing node needs firmware 0.3.2: the 0.3.1 build lacked the Bluetooth central role and failed with "konnte das Koppeln nicht starten". Update the nodes on the *Knoten* page; the server picks the strongest node that runs 0.3.2.
- The nodes' own Bluetooth advertisements ("BLE-Loc") no longer appear in the device search.
- A pairing no longer picks up the key of a pairing that finished just before.
- Positions follow a walking person faster: the RSSI filter reacts within about a second instead of about five, and the position updates twice a second. In the simulated demo house the 90th percentile error drops from 1.48 m to 1.28 m and the room is right in 89.6 % instead of 86.7 % of the cases.
- Firmware updates report their progress and the reason when they fail; the node details in Home Assistant show it (node firmware 0.3.2). The server logs every firmware download.
- The app's own sidebar entry is called *BLE-Loc Server* with its own icon, so it no longer looks like a second copy of the BLE-Loc page. Switch it off under *Show in sidebar* if you do not need it.

## 0.3.1

- Add devices by name: *Gerät hinzufügen* in the Home Assistant page (tab *Geräte*) and on the *Geräte* page of the web UI. The nodes scan actively for 3 minutes and report names and manufacturers; pick the device from the list.
- Phones and watches with a changing address: the nearest node connects to the device, pairs with it and fetches its key (IRK). Confirm the pairing request on the device; nobody types a 32-character key anymore. Devices that accept no connections pair with the node in their Bluetooth settings instead.
- Tags with a fixed address, iBeacons and Find My tags are added with one click.
- New API endpoints: `POST`/`DELETE /api/v1/setup/scan`, `GET /api/v1/setup/candidates`, `POST /api/v1/setup`, `GET`/`DELETE /api/v1/setup/{id}`.
- Floors and rooms are linked to Home Assistant by list: the integration sends its floors and areas to the server, and the web UI offers them as selects when creating or editing a floor or room. Choosing an HA floor or area fills in its name and level; areas of the matching floor come first. New endpoint `PUT /api/v1/ha/registry`.
- Node firmware 0.3.1: pairing as central (`PAIR` command), active scanning during the search, `connectable` and `company_id` in measurements. Update the nodes on the *Knoten* page.

## 0.3.0

- BLE-Loc page in the Home Assistant sidebar, built like Home Assistant's own pages and usable in the Companion app: live map per floor with devices, accuracy circles and nodes, node and device lists, details with identify, firmware update and position, alerts for offline, new and unplaced nodes and available updates.
- Place nodes on the map in Home Assistant: drag them, drag them from the list onto the map or tap the spot; height and coordinates in the *Position* tab.
- Adopt new nodes from Home Assistant: nodes found on the network appear in the list, and *Per IP-Adresse hinzufügen* covers nodes in other subnets.
- New API endpoints for the page: `GET /api/v1/site`, `GET /api/v1/plans/{floorId}`, `PUT /api/v1/nodes/{id}/position`, `GET /api/v1/discovered`, `POST /api/v1/discovered/adopt`.

- Nodes can be set up on their hotspot page with just the WLAN. Key and admin password are optional there; the node then appears in BLE-Loc under *Knoten* and is adopted with one click (node firmware 0.2.2).
- A node with an admin password from the hotspot page can still be adopted: enter that password in the *Admin-Passwort* field (BLE-Loc) or in the Home Assistant card.
- Firmware updates over the air: the server image ships the node firmware for all boards. *Knoten* shows *Update auf x.y.z* per node and *Alle aktualisieren*; the API offers `POST /api/v1/nodes/{id}/update` and reports `board`, `firmware_latest` and `update_available` per node.
- Node firmware 0.2.2.

## 0.2.2

- *Identify* for nodes: the BLE-Loc integration adds an *Identify* button to every node, and the server offers `POST /api/v1/nodes/{id}/identify`. The node blinks its status LED, white on boards with an RGB LED.
- Node firmware 0.2.1 supports the Seeed XIAO ESP32S3 and the Waveshare ESP32-C6-LCD-1.47 and drives the RGB LEDs of the Atom S3 Lite and the ESP32-C3-DevKitM-1.
- Pairing a phone at a node: the node now advertises its name in the main advertising packet and offers the Device Information and Battery services, as phones expect from a Bluetooth keyboard.
- Home Assistant no longer shows a second setup card for a node that it has just adopted.
- The web UI opens in the Home Assistant sidebar and the Companion app again. Requests through ingress failed with an empty page (401) unless the browser still held a BLE-Loc login cookie.
- The *Live-Karte* tab no longer ends in a 404 behind ingress.
- Nodes page: drag nodes from a list onto the floor plan, move them there, set their mounting height, identify them or take them off the plan. On touch screens the grip handle drags, or a tap on a node and a tap on the plan places it.
- Saving a node with an empty name no longer fails.

## 0.2.0

- Nodes can be added from Home Assistant: the BLE-Loc integration finds new nodes via Bluetooth (setup of the WLAN) or mDNS and adopts them. The server offers `POST /api/v1/nodes/{id}/adopt` for this.
- Requires node firmware 0.2.0 for the Bluetooth setup and the adoption.

## 0.1.0

- First release of the BLE-Loc app: server with web UI via ingress, UDP receiver for the ESP32 nodes on port 47900, mDNS announcement and Supervisor discovery for the BLE-Loc integration.
