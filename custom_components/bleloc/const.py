"""Constants for the BLE-Loc integration."""

from __future__ import annotations

from typing import Final

DOMAIN: Final = "bleloc"

DEFAULT_PORT: Final = 8080
DEFAULT_NAME: Final = "BLE-Loc"

CONF_SERVER_ID: Final = "server_id"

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


def signal_new(entry_id: str, kind: str) -> str:
    """Dispatcher signal carrying a list of newly seen object ids."""
    return f"{DOMAIN}_{entry_id}_new_{kind}"
