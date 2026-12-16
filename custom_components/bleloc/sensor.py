"""Room, floor and person count sensors for BLE-Loc."""

from __future__ import annotations

from typing import Any

from homeassistant.components.sensor import SensorEntity, SensorStateClass
from homeassistant.core import HomeAssistant
from homeassistant.helpers.entity_platform import AddConfigEntryEntitiesCallback

from . import BleLocConfigEntry
from .const import KIND_DEVICE, KIND_ROOM
from .entity import BleLocEntity, setup_platform_entities
from .hub import BleLocHub

_POSITION_ATTRS = (
    "x",
    "y",
    "z",
    "uncertainty",
    "confidence",
    "last_seen",
    "room_id",
    "ha_area_id",
    "floor_id",
)


async def async_setup_entry(
    hass: HomeAssistant,
    entry: BleLocConfigEntry,
    async_add_entities: AddConfigEntryEntitiesCallback,
) -> None:
    """Set up sensors."""
    setup_platform_entities(
        hass,
        entry.runtime_data,
        async_add_entities,
        {
            KIND_DEVICE: lambda hub, oid: [
                BleLocRoomSensor(hub, oid),
                BleLocFloorSensor(hub, oid),
            ],
            KIND_ROOM: lambda hub, oid: [BleLocPersonCountSensor(hub, oid)],
        },
    )


class BleLocRoomSensor(BleLocEntity, SensorEntity):
    """Current room of a device; position details as attributes."""

    _attr_translation_key = "room"

    def __init__(self, hub: BleLocHub, object_id: str) -> None:
        super().__init__(hub, KIND_DEVICE, object_id, "room")

    @property
    def native_value(self) -> str | None:
        """Room name, None while unknown or away."""
        data = self.data
        return data.get("room_name") or self.hub.room_name(data.get("room_id"))

    @property
    def extra_state_attributes(self) -> dict[str, Any]:
        """Position in metres and quality of the estimate."""
        data = self.data
        return {attr: data.get(attr) for attr in _POSITION_ATTRS}


class BleLocFloorSensor(BleLocEntity, SensorEntity):
    """Current floor of a device."""

    _attr_translation_key = "floor"

    def __init__(self, hub: BleLocHub, object_id: str) -> None:
        super().__init__(hub, KIND_DEVICE, object_id, "floor")

    @property
    def native_value(self) -> str | None:
        """Floor name, None while unknown or away."""
        data = self.data
        if name := data.get("floor_name"):
            return name
        floor = self.hub.floors.get(str(data.get("floor_id")))
        return floor.get("name") if floor else None


class BleLocPersonCountSensor(BleLocEntity, SensorEntity):
    """Number of persons in a room."""

    _attr_translation_key = "persons"
    _attr_state_class = SensorStateClass.MEASUREMENT

    def __init__(self, hub: BleLocHub, object_id: str) -> None:
        super().__init__(hub, KIND_ROOM, object_id, "persons")

    @property
    def native_value(self) -> int | None:
        """Person count reported by the server."""
        count = self.data.get("person_count")
        return None if count is None else int(count)

    @property
    def extra_state_attributes(self) -> dict[str, Any]:
        """Devices currently in the room."""
        return {"devices": list(self.data.get("devices") or [])}
