"""BLE-Loc: room and position tracking from a BLE-Loc server."""

from __future__ import annotations

from homeassistant.config_entries import ConfigEntry
from homeassistant.const import CONF_API_KEY, CONF_HOST, CONF_PORT, Platform
from homeassistant.core import HomeAssistant
from homeassistant.exceptions import ConfigEntryAuthFailed, ConfigEntryNotReady
from homeassistant.helpers import device_registry as dr
from homeassistant.helpers import config_validation as cv
from homeassistant.helpers.aiohttp_client import async_get_clientsession
from homeassistant.helpers.typing import ConfigType
from homeassistant.loader import async_get_integration

from .api import BleLocAuthError, BleLocClient, BleLocConnectionError
from .const import DEFAULT_NAME, DOMAIN
from .hub import BleLocHub
from .panel import async_register_panel, async_remove_panel, async_setup_panel_backend

CONFIG_SCHEMA = cv.config_entry_only_config_schema(DOMAIN)

PLATFORMS: list[Platform] = [
    Platform.BINARY_SENSOR,
    Platform.BUTTON,
    Platform.DEVICE_TRACKER,
    Platform.SENSOR,
]

type BleLocConfigEntry = ConfigEntry[BleLocHub]


async def async_setup(hass: HomeAssistant, config: ConfigType) -> bool:
    """Register the panel backend (static files, WebSocket commands) once."""
    await async_setup_panel_backend(hass)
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
    hub.async_assign_room_areas()
    hub.async_start()
    entry.async_on_unload(hub.async_stop)
    integration = await async_get_integration(hass, DOMAIN)
    await async_register_panel(hass, str(integration.version))
    return True


async def async_unload_entry(hass: HomeAssistant, entry: BleLocConfigEntry) -> bool:
    """Unload a config entry."""
    unloaded = await hass.config_entries.async_unload_platforms(entry, PLATFORMS)
    others = [
        e
        for e in hass.config_entries.async_loaded_entries(DOMAIN)
        if e.entry_id != entry.entry_id
    ]
    if unloaded and not others:
        async_remove_panel(hass)
    return unloaded
