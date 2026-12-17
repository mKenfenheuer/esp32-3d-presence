"""Base entity and platform helpers for BLE-Loc."""

from __future__ import annotations

from collections.abc import Callable, Iterable
from typing import Any

from homeassistant.core import HomeAssistant, callback
from homeassistant.helpers.device_registry import (
    CONNECTION_NETWORK_MAC,
    DeviceInfo,
    format_mac,
)
from homeassistant.helpers.dispatcher import async_dispatcher_connect
from homeassistant.helpers.entity import Entity
from homeassistant.helpers.entity_platform import AddConfigEntryEntitiesCallback

from .const import (
    DOMAIN,
    KIND_DEVICE,
    KIND_NODE,
    KIND_ROOM,
    signal_connection,
    signal_new,
    signal_removed,
    signal_update,
)
from .hub import BleLocHub

_MODELS = {KIND_DEVICE: "Tracked device", KIND_ROOM: "Room", KIND_NODE: "Node"}


class BleLocEntity(Entity):
    """Entity bound to one object (device, room or node) of the server."""

    _attr_has_entity_name = True
    _attr_should_poll = False

    def __init__(self, hub: BleLocHub, kind: str, object_id: str, key: str) -> None:
        self.hub = hub
        self.kind = kind
        self.object_id = object_id
        self._attr_unique_id = f"{hub.server_id}_{kind}_{object_id}_{key}"
        self._attr_device_info = self._build_device_info()

    @property
    def data(self) -> dict[str, Any]:
        """Current object data; empty if the object was removed."""
        return self.hub.get(self.kind, self.object_id) or {}

    @property
    def available(self) -> bool:
        """Available while connected and the object exists on the server."""
        return (
            self.hub.connected and self.hub.get(self.kind, self.object_id) is not None
        )

    def _build_device_info(self) -> DeviceInfo:
        data = self.data
        info = DeviceInfo(
            identifiers={
                (DOMAIN, f"{self.hub.server_id}_{self.kind}_{self.object_id}")
            },
            name=data.get("name") or self.object_id,
            manufacturer="BLE-Loc",
            model=_MODELS[self.kind],
        )
        if self.hub.server_device_id is not None:
            info["via_device_id"] = self.hub.server_device_id
        # No suggested_area: Home Assistant would prefix the entity ids with the
        # area name ("kuche_kuche_occupied"). Rooms get their area assigned by
        # the hub once the device exists (see BleLocHub.async_assign_room_areas).
        if self.kind == KIND_NODE:
            info["sw_version"] = data.get("firmware")
            info["serial_number"] = self.object_id
            if str(data.get("board") or "").lower().startswith("esphome"):
                # An ESPHome device with the bleloc component: its node id is the MAC
                # address the ESPHome integration registers for the same hardware.
                info["model"] = "ESPHome node"
                if data.get("firmware"):
                    info["sw_version"] = f"ESPHome {data['firmware']}"
                info["connections"] = {
                    (CONNECTION_NETWORK_MAC, format_mac(self.object_id))
                }
        return info

    async def async_added_to_hass(self) -> None:
        """Subscribe to object and connection updates."""
        entry_id = self.hub.entry.entry_id
        self.async_on_remove(
            async_dispatcher_connect(
                self.hass,
                signal_update(entry_id, self.kind, self.object_id),
                self._handle_update,
            )
        )
        self.async_on_remove(
            async_dispatcher_connect(
                self.hass, signal_connection(entry_id), self._handle_update
            )
        )

    @callback
    def _handle_update(self) -> None:
        self.async_write_ha_state()


def setup_platform_entities(
    hass: HomeAssistant,
    hub: BleLocHub,
    async_add_entities: AddConfigEntryEntitiesCallback,
    factories: dict[str, Callable[[BleLocHub, str], Iterable[Entity]]],
) -> None:
    """Add entities for all known objects and for objects that appear later."""
    for kind, factory in factories.items():
        created: set[str] = set(hub.objects[kind])
        entities = [e for oid in hub.objects[kind] for e in factory(hub, oid)]
        if entities:
            async_add_entities(entities)

        @callback
        def _add_new(object_ids: list[str], factory=factory, created=created) -> None:
            # An object that was removed and comes back keeps its entities;
            # they already received an update signal from the hub.
            fresh = [oid for oid in object_ids if oid not in created]
            created.update(fresh)
            if fresh:
                async_add_entities([e for oid in fresh for e in factory(hub, oid)])

        hub.entry.async_on_unload(
            async_dispatcher_connect(
                hass, signal_new(hub.entry.entry_id, kind), _add_new
            )
        )

        @callback
        def _forget(object_ids: list[str], created=created) -> None:
            # The registry removed their entities; an object that comes back gets new ones.
            created.difference_update(object_ids)

        hub.entry.async_on_unload(
            async_dispatcher_connect(
                hass, signal_removed(hub.entry.entry_id, kind), _forget
            )
        )
