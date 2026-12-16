"""Identify button for BLE-Loc nodes."""

from __future__ import annotations

from homeassistant.components.button import ButtonDeviceClass, ButtonEntity
from homeassistant.const import EntityCategory
from homeassistant.core import HomeAssistant
from homeassistant.exceptions import HomeAssistantError
from homeassistant.helpers.entity_platform import AddConfigEntryEntitiesCallback

from . import BleLocConfigEntry
from .api import BleLocError
from .const import DOMAIN, KIND_NODE
from .entity import BleLocEntity, setup_platform_entities
from .hub import BleLocHub

IDENTIFY_SECONDS = 10


async def async_setup_entry(
    hass: HomeAssistant,
    entry: BleLocConfigEntry,
    async_add_entities: AddConfigEntryEntitiesCallback,
) -> None:
    """Set up buttons."""
    setup_platform_entities(
        hass,
        entry.runtime_data,
        async_add_entities,
        {KIND_NODE: lambda hub, oid: [BleLocNodeIdentifyButton(hub, oid)]},
    )


class BleLocNodeIdentifyButton(BleLocEntity, ButtonEntity):
    """Makes the status LED of the node blink."""

    _attr_device_class = ButtonDeviceClass.IDENTIFY
    _attr_entity_category = EntityCategory.CONFIG

    def __init__(self, hub: BleLocHub, object_id: str) -> None:
        super().__init__(hub, KIND_NODE, object_id, "identify")

    @property
    def available(self) -> bool:
        """Only an online node can blink."""
        return super().available and bool(self.data.get("online"))

    async def async_press(self) -> None:
        """Send the identify command through the server."""
        try:
            await self.hub.client.async_identify_node(self.object_id, IDENTIFY_SECONDS)
        except BleLocError as err:
            raise HomeAssistantError(
                translation_domain=DOMAIN,
                translation_key="identify_failed",
                translation_placeholders={"error": str(err)},
            ) from err
