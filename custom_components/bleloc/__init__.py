"""BLE-Loc: room and position tracking from a BLE-Loc server."""

from __future__ import annotations

from homeassistant.config_entries import ConfigEntry
from homeassistant.const import CONF_API_KEY, CONF_HOST, CONF_PORT, Platform
from homeassistant.core import HomeAssistant
from homeassistant.exceptions import ConfigEntryAuthFailed, ConfigEntryNotReady
from homeassistant.helpers import config_validation as cv
from homeassistant.helpers import device_registry as dr
from homeassistant.helpers.aiohttp_client import async_get_clientsession
from homeassistant.helpers.typing import ConfigType

from .api import BleLocAuthError, BleLocClient, BleLocConnectionError
from .const import DEFAULT_NAME, DOMAIN
from .hub import BleLocHub
from .twin import TwinSync, async_setup_twin_api

CONFIG_SCHEMA = cv.config_entry_only_config_schema(DOMAIN)

PLATFORMS: list[Platform] = [
    Platform.BINARY_SENSOR,
    Platform.BUTTON,
    Platform.DEVICE_TRACKER,
    Platform.SENSOR,
]

type BleLocConfigEntry = ConfigEntry[BleLocHub]


async def async_setup(hass: HomeAssistant, config: ConfigType) -> bool:
    """Register the WebSocket command Digital Twin uses for live positions."""
    async_setup_twin_api(hass)
    return True


async def async_setup_entry(hass: HomeAssistant, entry: BleLocConfigEntry) -> bool:
    """Set up BLE-Loc from a config entry."""
    client = BleLocClient(
        async_get_clientsession(hass),
        entry.data[CONF_HOST],
        entry.data[CONF_PORT],
        entry.data[CONF_API_KEY],
    )
    hub = BleLocHub(hass, entry, client)
    try:
        await hub.async_setup()
    except BleLocAuthError as err:
        raise ConfigEntryAuthFailed(str(err)) from err
    except BleLocConnectionError as err:
        raise ConfigEntryNotReady(str(err)) from err

    entry.runtime_data = hub

    server_device = dr.async_get(hass).async_get_or_create(
        config_entry_id=entry.entry_id,
        identifiers={(DOMAIN, hub.server_id)},
        manufacturer="BLE-Loc",
        model="BLE-Loc server",
        name=hub.info.get("name") or DEFAULT_NAME,
        sw_version=hub.info.get("version"),
        configuration_url=client.base_url,
    )
    hub.server_device_id = server_device.id

    await hass.config_entries.async_forward_entry_setups(entry, PLATFORMS)
    hub.async_remove_stale_devices()
    hub.async_assign_room_areas()
    hub.async_start()
    entry.async_on_unload(hub.async_stop)
    # Digital Twin, when installed, owns the floor plans; BLE-Loc shows its devices there.
    hub.twin = TwinSync(hub)
    hub.twin.async_start()
    entry.async_on_unload(hub.twin.async_stop)
    return True


async def async_unload_entry(hass: HomeAssistant, entry: BleLocConfigEntry) -> bool:
    """Unload a config entry."""
    return await hass.config_entries.async_unload_platforms(entry, PLATFORMS)


async def async_remove_config_entry_device(
    hass: HomeAssistant, entry: BleLocConfigEntry, device_entry: dr.DeviceEntry
) -> bool:
    """Allow deleting a device whose object no longer exists on the server."""
    hub = entry.runtime_data
    for domain, identifier in device_entry.identifiers:
        if domain != DOMAIN:
            continue
        if identifier == hub.server_id:
            return False
        found = hub.object_of(identifier)
        if found is not None:
            return hub.get(*found) is None
    return True
