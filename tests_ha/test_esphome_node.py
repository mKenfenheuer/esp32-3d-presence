"""ESPHome devices with the bleloc component appear as nodes with their MAC address."""

from __future__ import annotations

from homeassistant.core import HomeAssistant
from homeassistant.helpers import device_registry as dr

from .conftest import DOMAIN, SERVER_ID, FakeBleLocServer
from .test_init import setup

NODE = (DOMAIN, f"{SERVER_ID}_node_240ac4123456")
MAC = (dr.CONNECTION_NETWORK_MAC, "24:0a:c4:12:34:56")


async def test_esphome_node_carries_mac(
    hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry
) -> None:
    """The node device names ESPHome and carries the MAC the ESPHome integration uses."""
    fake_server.snapshot["nodes"][0].update(board="esphome", firmware="2026.12.1")
    await setup(hass, fake_server, config_entry)

    device = dr.async_get(hass).async_get_device_by_identifier(NODE, config_entry.entry_id)
    assert device is not None
    assert MAC in device.connections
    assert device.model == "ESPHome node"
    assert device.sw_version == "ESPHome 2026.12.1"
    assert device.name == "Küche Ost"


async def test_firmware_node_without_connections(
    hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry
) -> None:
    """A node with the BLE-Loc firmware keeps its device as before."""
    await setup(hass, fake_server, config_entry)

    device = dr.async_get(hass).async_get_device_by_identifier(NODE, config_entry.entry_id)
    assert device is not None
    assert not device.connections
    assert device.model == "Node"
    assert device.sw_version == "0.1.0"
