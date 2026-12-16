"""BLE-Loc: room and position tracking from a BLE-Loc server."""

from __future__ import annotations

from homeassistant.config_entries import ConfigEntry
from homeassistant.const import CONF_API_KEY, CONF_HOST, CONF_PORT, Platform
from homeassistant.core import HomeAssistant
from homeassistant.exceptions import ConfigEntryAuthFailed, ConfigEntryNotReady
from homeassistant.helpers import device_registry as dr
from homeassistant.helpers.aiohttp_client import async_get_clientsession

from .api import BleLocAuthError, BleLocClient, BleLocConnectionError
from .const import DEFAULT_NAME, DOMAIN
from .hub import BleLocHub

PLATFORMS: list[Platform] = [
    Platform.BINARY_SENSOR,
    Platform.BUTTON,
    Platform.DEVICE_TRACKER,
    Platform.SENSOR,
]

type BleLocConfigEntry = ConfigEntry[BleLocHub]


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
    hub.async_assign_room_areas()
    hub.async_start()
    entry.async_on_unload(hub.async_stop)
    return True


async def async_unload_entry(hass: HomeAssistant, entry: BleLocConfigEntry) -> bool:
    """Unload a config entry."""
    return await hass.config_entries.async_unload_platforms(entry, PLATFORMS)
