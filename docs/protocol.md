# Node protocol (UDP)

Nodes and server exchange signed UDP datagrams on port 47900 (configurable). The payload of every datagram is one Protocol Buffers message from [proto/bleloc.proto](../proto/bleloc.proto). This document defines the framing, the session rules and the test vectors that firmware and server must both pass.

## Frame

All multi-byte integers are big-endian.

| Offset | Size | Field | Content |
| --- | --- | --- | --- |
| 0 | 2 | Magic | ASCII `BP` (0x42 0x50) |
| 2 | 1 | Version | 1 |
| 3 | 1 | Type | see table below |
| 4 | 6 | Node id | base MAC of the ESP32, as printed (`24:0A:C4:12:34:56` → `24 0A C4 12 34 56`) |
| 10 | 4 | Sequence | per sender and direction, strictly increasing |
| 14 | 4 | Timestamp | sender uptime in ms (node), server uptime in ms (server); wraps after 49.7 days |
| 18 | n | Payload | protobuf message for the type |
| 18+n | 16 | HMAC | HMAC-SHA256(node key, bytes 0 .. 18+n-1), first 16 bytes |

A frame is at most 1200 bytes. Frames from the server carry the node id of the receiving node.

| Type | Name | Direction | Payload | Acknowledged by |
| --- | --- | --- | --- | --- |
| 0x01 | `MEASUREMENTS` | node → server | `Measurements` | – |
| 0x02 | `HEARTBEAT` | node → server | `Heartbeat` | – |
| 0x03 | `HELLO` | node → server | `Hello` | `CONFIG` if the hash differs, otherwise `ACK` |
| 0x04 | `CONFIG` | server → node | `Config` | `ACK` |
| 0x05 | `COMMAND` | server → node | `Command` | `ACK` |
| 0x06 | `ENROLLED` | node → server | `Enrolled` | `ACK` |
| 0x07 | `ACK` | both | `Ack` | – |

## Keys

Each node has its own 256-bit key. The server generates it when an administrator adds the node and shows it as 64 hex characters. The node's web page stores it in NVS together with the WLAN credentials. Frames with a wrong HMAC are dropped without reply. Exception: frames from a node id the server does not know appear as "pending" in the web UI (memory only), so the administrator can add the node with one click.

## Sessions and replay protection

The node keeps a `boot_count` in NVS and increments it on every boot. It also draws a random 32-bit `session` per boot and starts its sequence counter at 1.

**Server accepts a HELLO** when one of these holds:

1. `boot_count` is greater than the stored value for this node (new boot), or
2. `challenge` equals the challenge of a `REQUEST_HELLO` the server sent in the last 30 s, or
3. `boot_count` equals the stored value and the sequence number is greater than the last accepted one (reconnect within the same boot).

An accepted HELLO opens a session: the server stores `session`, `boot_count`, the sequence number and the clock offset `server_now - timestamp`.

**Server accepts other frames** only within an open session, with a sequence number greater than the last accepted one and a timestamp within ±5 s of `timestamp + offset`. Without a session the server answers at most once per 5 s with `COMMAND REQUEST_HELLO` and a fresh random challenge. The server persists `boot_count` and the last sequence number with every heartbeat.

**Node accepts server frames** only with a valid HMAC, a sequence number greater than the last accepted server sequence number of this boot, and `session` equal to its own session. The single exception is `COMMAND REQUEST_HELLO`, which the node accepts with any session and any sequence number. The node answers it with a `HELLO` that carries the challenge, not with an `ACK`.

**Server sequence numbers** must keep rising per node across server restarts, otherwise a running node ignores the server until it reboots. The server stores its last sequence number per node with every heartbeat and continues 100 000 above the stored value after a restart.

**Retries:** frames that need an acknowledgement are repeated up to five times after 250 ms, 500 ms, 1 s, 2 s and 4 s. A repeated frame gets a new sequence number and timestamp, so the receiver acknowledges the newest copy. The server marks a node offline after three missed heartbeats.

## Config hash

`config_hash` is the first four bytes (big-endian) of SHA-256 over the exact `Config` payload bytes the node applied. The node reports it in `HELLO` and `HEARTBEAT`. The server sends a new `CONFIG` if the value differs from the hash of the configuration it would send now.

The payload contains `session`, which changes with every boot. A node therefore receives one `CONFIG` after each boot even if nothing else changed. Within a session the hash stays stable, and the server compares it against the bytes it built for that session.

## Device ids

The node derives one id per advertisement in this order:

| Order | Condition | Id |
| --- | --- | --- |
| 1 | address is a resolvable private address and one of the configured IRKs resolves it | `irk:<KnownIrk.id>` |
| 2 | Apple manufacturer data (0x004C) type 0x02, length 0x15 (iBeacon) | `ibeacon:<uuid lowercase with dashes>-<major>-<minor>` |
| 3 | Apple manufacturer data type 0x12 (Find My) | `findmy:<address 12 hex lowercase>` |
| 4 | public or static random address | `mac:<address 12 hex lowercase>` |
| 5 | unresolved resolvable private address, only with `report_unresolved_rpa` | `rpa:<address 12 hex lowercase>` |

Non-resolvable private addresses are not reported. For iBeacons the node puts the measured power into `tx_power`. Advertisements with an id that starts with one of `ignore_prefixes` are dropped.

The own beacon of every node uses `beacon_uuid`, `beacon_major` and `beacon_minor` from the config. The server assigns major and minor per node, so `ibeacon:<uuid>-<major>-<minor>` identifies the sending node in calibration measurements.

## IRK resolution

The address resolution follows Bluetooth Core Specification Vol 3, Part H, 2.2.2: `ah(k, r) = e(k, r') mod 2^24`, with `r' = padding(13 zero bytes) || prand` and AES-128 as `e`. The address is printed MSB first; its three most significant bytes are `prand`, the three least significant bytes are `hash`. IRKs travel MSB first. NimBLE stores keys LSB first, so the firmware reverses them.

## Enrollment and pairing

A node learns the IRK of a device by bonding with it. The server starts one of two ways with a `COMMAND`:

- `ENROLL_START` with `enroll_name` and `enroll_timeout_s`: the node advertises connectable under that name. The user pairs with it in the Bluetooth settings of the device, the way a keyboard pairs.
- `PAIR` with `pair_address` (6 bytes, MSB first), `pair_address_type` (0 public, 1 random) and `enroll_timeout_s` (node firmware 0.3.1 and later): the node pauses scanning, connects to the address as central and starts pairing. The device shows a pairing request that the user confirms. A node with older firmware answers `UNSUPPORTED`; a node that enrolls already answers `BUSY`.

Either way the node reports the result in `ENROLLED`: `irk` (16 bytes, MSB first), the identity `address` and `name` if the peer exposed one. A peer with a fixed identity address and no IRK leaves `irk` empty; the server then tracks it as `mac:<address>`. The node deletes the bond afterwards and resumes scanning. `ENROLL_STOP` ends either mode early.

While the server runs a device search, the config sets `report_names` and `report_unresolved_rpa`. The node then scans actively (scan requests) and fills `name`, `connectable` (advertisement type `ADV_IND` or `ADV_DIRECT_IND`) and `company_id` (first two bytes of the first manufacturer data, 0 if none) in each `Measurement`. Without `report_names` the node scans passively and leaves these fields empty.

## Test vectors

Firmware (Unity) and server (xUnit) both check these values.

**ah:** IRK `ec0234a357c8ad05341010a60a397d9b`, prand `708194` → hash `0dfbaa`. The address `70:81:94:0d:fb:aa` therefore resolves with this IRK.

**Frame:** key `000102…1f` (bytes 0 to 31), type `HEARTBEAT`, node id `240ac4123456`, sequence 7, timestamp 123456, payload `Heartbeat{firmware:"0.1.0", uptime_s:42}`:

```
payload  0a05302e312e30102a
frame    42500102240ac4123456000000070001e2400a05302e312e30102aa46cbeafc83dd1f24e7d5cb56eac7ff0
hmac     a46cbeafc83dd1f24e7d5cb56eac7ff0
```

**Config hash** of the payload bytes `0a05302e312e30102a`: `0x83cc9efc`.

## Discovery

The server announces `_bleloc._udp.local` (UDP port) and `_bleloc._tcp.local` (HTTP port) via mDNS. TXT records: `id=<server id>`, `version=<server version>`. Nodes take the first `_bleloc._udp` answer unless a fixed server address was entered on the node's web page. The server answers only to the source address of a valid frame.

## Limits

The nanopb limits in [proto/bleloc.options](../proto/bleloc.options) bind both sides. In particular, a `CONFIG` carries at most 24 IRKs and 8 ignore prefixes, and a `MEASUREMENTS` frame at most 32 entries.
