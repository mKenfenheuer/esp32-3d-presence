"""Device trackers for BLE-Loc devices (home / not_home)."""

from __future__ import annotations

from typing import Any

from homeassistant.components.device_tracker import BaseScannerEntity, SourceType
from homeassistant.core import HomeAssistant
from homeassistant.helpers.entity_platform import AddConfigEntryEntitiesCallback

from . import BleLocConfigEntry
from .const import KIND_DEVICE
from .entity import BleLocEntity, setup_platform_entities
from .hub import BleLocHub


async def async_setup_entry(
    hass: HomeAssistant,
    entry: BleLocConfigEntry,
    async_add_entities: AddConfigEntryEntitiesCallback,
) -> None:
    """Set up device trackers."""
    setup_platform_entities(
        hass,
        entry.runtime_data,
        async_add_entities,
        {KIND_DEVICE: lambda hub, oid: [BleLocDeviceTracker(hub, oid)]},
    )


class BleLocDeviceTracker(BleLocEntity, BaseScannerEntity):
    """Home when any node has seen the device within the server's away timeout."""

    _attr_name = None
    _attr_source_type = SourceType.BLUETOOTH_LE

    def __init__(self, hub: BleLocHub, object_id: str) -> None:
        super().__init__(hub, KIND_DEVICE, object_id, "tracker")

    @property
    def is_connected(self) -> bool | None:
        """Return the home state reported by the server."""
        home = self.data.get("home")
        return None if home is None else bool(home)

    @property
    def icon(self) -> str | None:
        """Icon configured on the server."""
        return self.data.get("icon")

    @property
    def extra_state_attributes(self) -> dict[str, Any]:
        """Room and person of the device."""
        data = self.data
        return {
            "person": data.get("person"),
            "kind": data.get("kind"),
            "room": data.get("room_name"),
            "floor": data.get("floor_name"),
        }
