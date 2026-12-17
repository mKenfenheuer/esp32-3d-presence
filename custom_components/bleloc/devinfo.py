"""Device registry fields of BLE-Loc nodes, shared by the entities and the hub."""

from __future__ import annotations

from typing import Any

from homeassistant.helpers.device_registry import CONNECTION_NETWORK_MAC, format_mac


def is_esphome(data: dict[str, Any]) -> bool:
    """Return True for an ESPHome device with the bleloc component."""
    return str(data.get("board") or "").lower().startswith("esphome")


def node_device_fields(object_id: str, data: dict[str, Any]) -> dict[str, Any]:
    """Model, software version, serial number and connections of a node device.

    An ESPHome node carries its MAC address: the node id is the MAC the ESPHome
    integration registers for the same hardware.
    """
    firmware = data.get("firmware")
    if not is_esphome(data):
        return {"model": "Node", "sw_version": firmware, "serial_number": object_id}
    return {
        "model": "ESPHome node",
        "sw_version": f"ESPHome {firmware}" if firmware else None,
        "serial_number": object_id,
        "connections": {(CONNECTION_NETWORK_MAC, format_mac(object_id))},
    }
