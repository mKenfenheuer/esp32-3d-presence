# External API (REST and WebSocket)

The Home Assistant integration and other clients use this API. Default HTTP port: 8080.

## Authentication

Every request carries an API key, created in the web UI under *Settings → API keys*:

```
Authorization: Bearer <api key>
```

The WebSocket endpoint accepts the same header. Clients that cannot set headers may pass `?access_token=<api key>` instead. Invalid keys get HTTP 401.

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
