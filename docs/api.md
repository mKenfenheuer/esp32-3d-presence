# External API (REST and WebSocket)

The Home Assistant integration and other clients use this API. Default HTTP port: 8080.

## Authentication

Every request carries an API key, created in the web UI under *Settings → API keys*:

```
Authorization: Bearer <api key>
```

The WebSocket endpoint accepts the same header. Clients that cannot set headers may pass `?access_token=<api key>` instead. Invalid keys get HTTP 401.

The web UI reaches the same routes under `/ui/api/...` with its login cookie or through Home Assistant ingress instead of a key. Requests that change data there need the header `RequestVerificationToken` from `meta[name=csrf-token]` of the page, and WebSocket connections must come from the same origin.

## REST

| Method | Path | Result |
| --- | --- | --- |
| GET | `/api/v1/info` | `Info` |
| GET | `/api/v1/state` | `Snapshot` |
| GET | `/api/v1/devices` | `Device[]` |
| GET | `/api/v1/devices/{id}` | `Device` |
| GET | `/api/v1/rooms` | `Room[]` |
| GET | `/api/v1/nodes` | `Node[]` |
| GET | `/api/v1/devices/{id}/history?from=<iso>&to=<iso>` | `HistoryEntry[]` |
| POST | `/api/v1/nodes/{id}/adopt` | `AdoptResult` |
| POST | `/api/v1/nodes/{id}/identify?seconds=10` | `{"ok": true, "seconds": 10}` |
| POST | `/api/v1/nodes/{id}/update` | HTTP 202 `{"ok": true, "version": "0.2.3"}` |
| PUT | `/api/v1/nodes/{id}/position` | `{"ok": true}` |
| GET | `/api/v1/placement` | `PlacementSuggestion[]` |
| POST | `/api/v1/nodes/{id}/placement` | `{"ok": true}` |
| GET | `/api/v1/site` | `Site` |
| GET | `/api/v1/plans/{floorId}` | plan image of the floor |
| GET | `/api/v1/discovered` | `DiscoveredNode[]` |
| POST | `/api/v1/discovered/adopt` | `{"ok": true, "id": "<node id>"}` |
| POST | `/api/v1/setup/scan` | `{"ok": true, "until": "<iso>"}` |
| DELETE | `/api/v1/setup/scan` | `{"ok": true}` |
| GET | `/api/v1/setup/candidates` | `{"active": true, "candidates": SetupCandidate[]}` |
| POST | `/api/v1/setup` | `SetupStatus` |
| GET | `/api/v1/setup/{id}` | `SetupStatus` |
| DELETE | `/api/v1/setup/{id}` | `{"ok": true}` |
| PUT | `/api/v1/ha/registry` | `{"ok": true, "floors": 3, "areas": 12}` |
| GET | `/api/v1/ha/registry` | floors and areas last sent by Home Assistant |
| GET | `/api/v1/twin` | `TwinStatus` |
| PUT | `/api/v1/twin` | `TwinStatus` |
| DELETE | `/api/v1/twin` | `TwinStatus` |

### Adopt a node

`POST /api/v1/nodes/{id}/adopt` registers a node and returns its key, so a client can provision the node (the Home Assistant integration uses it, see *Discovery*). The id is the node's base MAC as 12 hex characters, with or without colons. The JSON body is optional:

```json
{"name": "Küche Ost"}   // optional, at most 32 characters
```

- If the node is unknown, the server creates it with a new key, as *Nodes → Add* in the web UI does.
- If the node exists, the server replaces its key. The node can no longer connect with the old key. A non-empty `name` replaces the stored name; otherwise the name stays.
- If the node is connected to the server right now, the server keeps the key and answers HTTP 409. The node holds the current key and refuses a second adoption, so a new key would lock it out at its next restart. Reset the node first to adopt it again.

An invalid id or name gets HTTP 400 with `{"error": "..."}`. API keys have no scopes, so every API key may adopt nodes and read their keys.

### Identify a node

`POST /api/v1/nodes/{id}/identify` makes the status LED of the node blink for `seconds` (1 to 120, default 10): white on RGB LEDs, fast blinking on plain LEDs. An offline node gets HTTP 504, a node without a usable LED HTTP 409, both with `{"error": "..."}`.

### Update a node over the air

`POST /api/v1/nodes/{id}/update` sends the newest firmware for the node's board (bundled with the server or uploaded in the web UI). The node downloads it from the server, checks the SHA-256 and restarts. Answers: HTTP 202 when the update starts, 504 for an offline node, 404 without an image for the board, 409 if the node already runs that version.

### Site and node positions

`GET /api/v1/site` returns the floors with rooms, walls and zones and all nodes with their position, all in metres:

```json
{"floors": [{"id": "eg", "name": "Erdgeschoss", "level": 0, "elevation": 0, "width": 12, "depth": 9,
             "ha_floor_id": null, "pixels_per_metre": 50,
             "plan": {"url": "/api/v1/plans/eg?v=plan.png", "width": 12, "height": 9},
             "rooms": [{"id": "kueche", "name": "Küche", "ha_area_id": "kuche", "polygon": [[0, 0], [4, 0], [4, 4], [0, 4]]}],
             "walls": [{"id": 1, "x1": 0, "y1": 0, "x2": 12, "y2": 0, "attenuation_db": 3}],
             "zones": [{"id": 1, "kind": "stairs", "name": "Treppe", "polygon": [[8, 5], [12, 5], [12, 9], [8, 9]]}]}],
 "nodes": [{"id": "aabbccddeeff", "name": "Küche Ost", "floor_id": "eg", "x": 1.0, "y": 2.0, "z": 1.2, "online": true}]}
```

`PUT /api/v1/nodes/{id}/position` with `{"floor_id": "eg", "x": 1.0, "y": 2.0, "z": 1.2}` places or moves a node; `{"floor_id": null}` takes it off the plan. `z` is the mounting height above the floor, 0 to 10 m. The plan image of a floor comes from `GET /api/v1/plans/{floorId}`.

### Position suggestions for new nodes

For every enabled node without a position the server estimates where it hangs. It uses what the node hears (beacons of placed nodes, devices whose position the engine knows to 2.5 m), what placed nodes hear of the node's own beacon, and the Home Assistant area of the node's device (see below). A grid search over all floors fits the path loss and wall model of the engine; the unknown receive offset of the new node is solved along. The suggestions update every 15 s.

`GET /api/v1/placement` returns `[{"node_id", "floor_id", "floor_name", "x", "y", "room_id", "room_name", "accuracy", "floor_share", "nodes", "devices", "basis", "ha_area_id", "updated_at", "signals", "offline_nodes"}]`. `signals` lists what the estimate rests on: `{"direction", "node_id", "name", "floor_id", "x", "y", "value", "samples"}` with `direction` `heard` (the new node received a placed node's beacon, `value` in dBm), `heard_by` (a placed node received the new node's beacon, dBm) or `device` (a located device, `name` is the device, `value` in dB relative to its 1 m reference). A device whose reference level is not calibrated counts less, and its bins together count no more than the device as a whole. `offline_nodes` names placed nodes that are offline and therefore cannot contribute, or is `null`. `accuracy` is the spread in metres, `floor_share` the share of the estimate on the chosen floor (0 to 1), `nodes` and `devices` count what the estimate rests on. `basis` is `radio`, `radio+area` or `area` (room centre only, before the node heard enough). `POST /api/v1/nodes/{id}/placement` puts the node at its suggestion and keeps its height; without a suggestion it answers HTTP 404. Nothing moves on its own: the user confirms the suggestion.

### Nodes waiting for adoption

Nodes without a key announce `_bleloc-node._tcp` over mDNS. `GET /api/v1/discovered` lists the ones the server has seen in the last 3 minutes: `{"id", "address", "port", "board", "firmware", "name", "last_seen"}`. `POST /api/v1/discovered/adopt` with `{"host": "10.0.0.7", "port": 80, "name": "Flur", "admin": "…"}` adopts a node over its HTTP API: the server creates the key and sends it to the node together with its own address. `host` can also be a host name such as `bleloc-57926c.local`; `admin` is needed only if the node has an admin password. Failures answer HTTP 409 with `{"error": "..."}`.

### Add a device by name

`POST /api/v1/setup/scan` starts a device search for 3 minutes: the nodes scan actively and report names, manufacturers and whether a device accepts connections. Every `GET /api/v1/setup/candidates` during the search extends it; `DELETE /api/v1/setup/scan` ends it.

A `SetupCandidate` is a device the nodes received in the last 45 s that BLE-Loc does not track yet: `{"id", "label", "name", "vendor", "kind", "method", "can_phone_pair", "rssi", "node_id", "node_name", "last_seen"}`. `kind` is `private` (changing address), `fixed`, `ibeacon` or `findmy`. `method` says how the device is added:

- `add`: fixed address, iBeacon or Find My. `POST /api/v1/setup` creates the device at once and answers `state: "done"`.
- `pair`: changing address, connectable. The nearest node connects, pairs and fetches the IRK. The device shows a pairing request.
- `phone`: changing address, not connectable. The nearest node advertises as "BLE-Loc"; the user pairs with it in the Bluetooth settings of the device.

`POST /api/v1/setup` takes `{"candidate_id", "name", "kind": "person" | "item", "person", "icon", "method", "node_id"}`; only `candidate_id` is required. `method` can force `phone` for a `pair` candidate. The answer is a `SetupStatus`: `{"id", "state": "waiting" | "done" | "failed", "method", "node_id", "node_name", "device_id", "device_name", "error"}`. Poll `GET /api/v1/setup/{id}` about once a second until `state` changes; a pairing times out after 90 s. `DELETE /api/v1/setup/{id}` stops waiting. Errors before the start, for example a device that is out of range or a node with old firmware, answer HTTP 409 with `{"error": "..."}`.

### Floors and areas of Home Assistant

The integration sends `PUT /api/v1/ha/registry` with `{"floors": [{"floor_id", "name", "level", "icon"}], "areas": [{"area_id", "name", "floor_id", "icon"}], "node_areas": {"<node id>": "<area id>"}}` at setup, after each reconnect, when a new node appears and two seconds after a floor, an area or the area of a device changes in Home Assistant. `node_areas` holds the area of each node's device: the BLE-Loc node device, else a device with the node's MAC address (the ESPHome device of an ESPHome node). The server keeps the lists in `ha-registry.json` in its data folder and offers them as selects for the HA floor of a floor and the HA area of a room. Without a registry the web UI shows text fields.

### Floor plans from Digital Twin

`PUT /api/v1/twin` takes `{"revision", "levels": [{"id", "name", "kind", "floor_id", "elevation", "height", "elements"}]}` in Digital Twin's units (centimetres) and replaces the server's floors, rooms, walls and zones with the imported storeys. The answer is a `TwinStatus`: `{"active", "revision", "origin": {"x", "y"}, "floors": [{"id", "level_id", "name"}], "imported_at"}`. A BLE-Loc position in metres maps back to Digital Twin as `x_cm = origin.x + x * 100`, likewise for `y`. While `active` is true, the floor plan editor refuses changes. `DELETE /api/v1/twin` hands the floors back to the editor; they stay as imported. A layout without any usable storey answers HTTP 422.

## WebSocket

`GET /api/v1/ws` upgrades to a WebSocket. The server sends JSON text messages; the client does not need to send anything. The server sends a WebSocket ping every 30 s.

```json
{"type": "snapshot", "data": Snapshot}        // first message after connect
{"type": "device",   "data": Device}          // position, room or state changed
{"type": "room",     "data": Room}            // occupancy changed
{"type": "node",     "data": Node}            // online state or name changed
{"type": "removed",  "data": {"kind": "device|room|node", "id": "..."}}
{"type": "config_changed"}                     // devices, rooms or nodes added; reload snapshot
```

Device messages for moving devices are throttled to at most 2 per second and device. Room and node messages are sent on change only.

## Objects

All timestamps are ISO 8601 in UTC. Coordinates are metres in the floor plan coordinate system.

```jsonc
// Info
{"id": "c0ffee12", "name": "BLE-Loc", "version": "0.1.0"}

// Snapshot
{"server": Info, "floors": Floor[], "rooms": Room[], "devices": Device[], "nodes": Node[]}

// Floor
{"id": "eg", "name": "EG", "level": 0, "ha_floor_id": "erdgeschoss"}

// Device
{
  "id": "phone-max",               // stable slug
  "name": "iPhone Max",
  "kind": "person",                // person | item
  "person": "Max",                 // may be null
  "icon": "mdi:cellphone",
  "home": true,                    // seen by any node within the away timeout
  "room_id": "kueche",             // null if unknown or away
  "room_name": "Küche",
  "ha_area_id": "kuche",           // Home Assistant area id of the room, may be null
  "floor_id": "eg",
  "floor_name": "EG",
  "x": 3.21, "y": 4.80, "z": 1.0,  // null if no position
  "uncertainty": 0.9,              // 95 % radius in metres
  "confidence": 0.82,              // share of particle mass in the room, 0..1
  "last_seen": "2026-12-16T18:04:11.231Z"
}

// Room
{
  "id": "kueche", "name": "Küche", "floor_id": "eg", "ha_area_id": "kuche",
  "occupied": true,                // at least one device of kind person
  "person_count": 1,
  "devices": ["phone-max"]         // all devices in the room
}

// Node
{
  "id": "240ac4123456", "name": "Küche Ost", "room_id": "kueche", "online": true,
  "firmware": "0.1.0", "wifi_rssi": -54, "last_seen": "2026-12-16T18:04:11.231Z"
}

// HistoryEntry
{"device_id": "phone-max", "room_id": "kueche", "floor_id": "eg", "from": "...", "to": "..."}

// AdoptResult
{
  "id": "240ac4123456",           // normalised node id
  "key": "9f86d0...",             // 64 lowercase hex characters (32-byte key)
  "created": true,                 // false if an existing node got a new key
  "udp_port": 47900                // UDP port of the server for the node
}
```

## Discovery

**Zeroconf:** the server announces `_bleloc._tcp.local.` with TXT `id` and `version`. The integration offers a config flow and asks only for the API key.

**Home Assistant app:** inside the app the server creates an API key for Home Assistant on first start and announces itself through the Supervisor discovery API as service `bleloc` with `{"host": "127.0.0.1", "port": 8080, "api_key": "...", "id": "..."}`. The integration then needs a single confirmation.

**Nodes without Wi-Fi:** an unprovisioned node advertises over Bluetooth the Improv Wi-Fi service UUID `00467768-6228-2272-4663-277478268000` and manufacturer data with company id `0xFFFF` followed by the 6-byte node id. The integration sends Wi-Fi settings over Improv and then adopts the node as described next.

**Nodes:** a node without a key announces `_bleloc-node._tcp.local.` on port 80 with TXT `id` (12 lowercase hex characters), `adopted` (`0` or `1`), `board`, `fw` and `name`. Home Assistant offers nodes with `adopted=0` for adoption. On confirmation the integration calls `POST /api/v1/nodes/{id}/adopt` and sends the key and the server address to the node with `POST http://<node>/api/adopt` (form fields `key`, `server_host`, `server_port`, `name`, `admin`). The node restarts and connects to the server.
