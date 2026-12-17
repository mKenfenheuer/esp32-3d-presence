"""Constants for the BLE-Loc integration."""

from __future__ import annotations

from typing import Final

DOMAIN: Final = "bleloc"

DEFAULT_PORT: Final = 8080
DEFAULT_NAME: Final = "BLE-Loc"

CONF_SERVER_ID: Final = "server_id"
# Admin password of the node web UI, set on every node adopted through this entry.
CONF_NODE_ADMIN_PASSWORD: Final = "node_admin_password"

# Wi-Fi settings last sent to a node over Bluetooth, offered again for the next node.
CONF_WIFI_SSID: Final = "wifi_ssid"
CONF_WIFI_PASSWORD: Final = "wifi_password"

NODE_SERVICE_TYPE: Final = "_bleloc-node._tcp.local."
NODE_HTTP_PORT: Final = 80
NODE_UDP_PORT: Final = 47900
# Unprovisioned nodes advertise company id 0xFFFF followed by the 6-byte node id.
BLE_MANUFACTURER_ID: Final = 0xFFFF
NODE_NAME_MAX: Final = 32
NODE_PASSWORD_MIN: Final = 8
NODE_PASSWORD_MAX: Final = 63

API_PREFIX: Final = "/api/v1"

# Reconnect backoff in seconds: 1, 2, 4, ... capped at 60.
RECONNECT_MIN: Final = 1.0
RECONNECT_MAX: Final = 60.0

# Client-side WebSocket heartbeat; the server pings every 30 s as well.
WS_HEARTBEAT: Final = 30.0
REQUEST_TIMEOUT: Final = 10.0

KIND_DEVICE: Final = "device"
KIND_ROOM: Final = "room"
KIND_NODE: Final = "node"
KINDS: Final = (KIND_DEVICE, KIND_ROOM, KIND_NODE)


def signal_update(entry_id: str, kind: str, object_id: str) -> str:
    """Dispatcher signal for a single object."""
    return f"{DOMAIN}_{entry_id}_{kind}_{object_id}"


def signal_connection(entry_id: str) -> str:
    """Dispatcher signal for connection state changes."""
    return f"{DOMAIN}_{entry_id}_connection"


def signal_trackers(entry_id: str) -> str:
    """Dispatcher signal for a new tracker list."""
    return f"{DOMAIN}_{entry_id}_trackers"


EVENT_UNKNOWN_TRACKER: Final = f"{DOMAIN}_unknown_tracker"
TRACKER_POLL_SECONDS: Final = 30


def signal_removed(entry_id: str, kind: str) -> str:
    """Dispatcher signal carrying a list of object ids removed from Home Assistant."""
    return f"{DOMAIN}_{entry_id}_removed_{kind}"


def signal_new(entry_id: str, kind: str) -> str:
    """Dispatcher signal carrying a list of newly seen object ids."""
    return f"{DOMAIN}_{entry_id}_new_{kind}"
