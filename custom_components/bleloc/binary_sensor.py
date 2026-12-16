"""Room occupancy and node connectivity for BLE-Loc."""

from __future__ import annotations

from homeassistant.components.binary_sensor import (
    BinarySensorDeviceClass,
    BinarySensorEntity,
)
from homeassistant.const import EntityCategory
from homeassistant.core import HomeAssistant
from homeassistant.helpers.entity_platform import AddConfigEntryEntitiesCallback

from . import BleLocConfigEntry
from .const import KIND_NODE, KIND_ROOM
from .entity import BleLocEntity, setup_platform_entities
from .hub import BleLocHub


async def async_setup_entry(
    hass: HomeAssistant,
    entry: BleLocConfigEntry,
    async_add_entities: AddConfigEntryEntitiesCallback,
) -> None:
    """Set up binary sensors."""
    setup_platform_entities(
        hass,
        entry.runtime_data,
        async_add_entities,
        {
            KIND_ROOM: lambda hub, oid: [BleLocOccupancySensor(hub, oid)],
            KIND_NODE: lambda hub, oid: [BleLocNodeOnlineSensor(hub, oid)],
        },
    )


class BleLocOccupancySensor(BleLocEntity, BinarySensorEntity):
    """On while at least one person is in the room."""

    _attr_device_class = BinarySensorDeviceClass.OCCUPANCY
    _attr_translation_key = "occupied"

    def __init__(self, hub: BleLocHub, object_id: str) -> None:
        super().__init__(hub, KIND_ROOM, object_id, "occupied")

    @property
    def is_on(self) -> bool | None:
        """Occupancy reported by the server."""
        occupied = self.data.get("occupied")
        return None if occupied is None else bool(occupied)


class BleLocNodeOnlineSensor(BleLocEntity, BinarySensorEntity):
    """Connection state of a node."""

    _attr_device_class = BinarySensorDeviceClass.CONNECTIVITY
    _attr_entity_category = EntityCategory.DIAGNOSTIC
    _attr_translation_key = "online"

    def __init__(self, hub: BleLocHub, object_id: str) -> None:
        super().__init__(hub, KIND_NODE, object_id, "online")

    @property
    def is_on(self) -> bool | None:
        """Online state reported by the server."""
        online = self.data.get("online")
        return None if online is None else bool(online)
