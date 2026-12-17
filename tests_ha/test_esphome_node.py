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


async def test_node_area_goes_to_the_server(
    hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry
) -> None:
    """The area of the ESPHome device with the node's MAC tells the server the room."""
    from homeassistant.helpers import area_registry as ar
    from pytest_homeassistant_custom_component.common import MockConfigEntry

    area = ar.async_get(hass).async_create("Küche")
    esphome_entry = MockConfigEntry(domain="esphome", data={})
    esphome_entry.add_to_hass(hass)
    dr.async_get(hass).async_get_or_create(
        config_entry_id=esphome_entry.entry_id,
        connections={MAC},
        identifiers={("esphome", "kueche-node")},
        name="Küche Node",
        suggested_area=None,
    )
    dev = dr.async_get(hass).async_get_device_by_identifier(
        ("esphome", "kueche-node"), esphome_entry.entry_id
    )
    assert dev is not None
    dr.async_get(hass).async_update_device(dev.id, area_id=area.id)

    fake_server.snapshot["nodes"][0].update(board="esphome", firmware="2026.12.1")
    await setup(hass, fake_server, config_entry)

    pushes = [p for p in fake_server.registry_pushes if p.get("node_areas")]
    assert pushes, fake_server.registry_pushes
    assert pushes[-1]["node_areas"] == {"240ac4123456": area.id}


async def test_node_device_follows_a_switch_to_esphome(
    hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry
) -> None:
    """A node reflashed with ESPHome updates its existing device without a restart."""
    await setup(hass, fake_server, config_entry)
    hub = config_entry.runtime_data
    node = dict(fake_server.snapshot["nodes"][0])
    node.update(board="esphome", firmware="2026.12.1", name="S3 Zero")
    hub._apply_object("node", node)
    await hass.async_block_till_done()

    device = dr.async_get(hass).async_get_device_by_identifier(NODE, config_entry.entry_id)
    assert device is not None
    assert device.name == "S3 Zero"
    assert device.model == "ESPHome node"
    assert device.sw_version == "ESPHome 2026.12.1"
    assert MAC in device.connections
