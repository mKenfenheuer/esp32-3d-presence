"""Objects deleted on the server leave Home Assistant's device registry."""

from __future__ import annotations

import copy

from homeassistant.core import HomeAssistant
from homeassistant.helpers import device_registry as dr
from homeassistant.helpers import entity_registry as er
from homeassistant.setup import async_setup_component

from .conftest import DOMAIN, SERVER_ID, FakeBleLocServer
from .test_init import setup, wait_for

DEVICE = (DOMAIN, f"{SERVER_ID}_device_phone-max")


def tracker_entities(hass: HomeAssistant, entry_id: str) -> list[str]:
    return [
        e.entity_id
        for e in er.async_entries_for_config_entry(er.async_get(hass), entry_id)
        if e.unique_id.startswith(f"{SERVER_ID}_device_phone-max")
    ]


async def test_removed_device_leaves_registry(hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry) -> None:
    """A "removed" message deletes the device and its entities; a returning device gets new ones."""
    await setup(hass, fake_server, config_entry)
    dev_reg = dr.async_get(hass)
    assert dev_reg.async_get_device_by_identifier(DEVICE, config_entry.entry_id)
    assert tracker_entities(hass, config_entry.entry_id)

    await fake_server.push({"type": "removed", "data": {"kind": "device", "id": "phone-max"}})
    await wait_for(hass, lambda: dev_reg.async_get_device_by_identifier(DEVICE, config_entry.entry_id) is None)
    assert tracker_entities(hass, config_entry.entry_id) == []

    await fake_server.push({"type": "device", "data": copy.deepcopy(fake_server.snapshot["devices"][0])})
    await wait_for(hass, lambda: dev_reg.async_get_device_by_identifier(DEVICE, config_entry.entry_id) is not None)
    await wait_for(hass, lambda: bool(tracker_entities(hass, config_entry.entry_id)))


async def test_snapshot_without_node_removes_it(hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry) -> None:
    """A node missing from the reloaded snapshot is removed; an empty list removes nothing."""
    await setup(hass, fake_server, config_entry)
    dev_reg = dr.async_get(hass)
    node = (DOMAIN, f"{SERVER_ID}_node_{fake_server.snapshot['nodes'][0]['id']}")
    assert dev_reg.async_get_device_by_identifier(node, config_entry.entry_id)

    # An empty list may be a fault: keep the devices.
    nodes = fake_server.snapshot["nodes"]
    fake_server.snapshot["nodes"] = []
    await fake_server.push({"type": "config_changed"})
    await hass.async_block_till_done()
    assert dev_reg.async_get_device_by_identifier(node, config_entry.entry_id)

    other = copy.deepcopy(nodes[0])
    other.update(id="112233445566", name="Neu")
    fake_server.snapshot["nodes"] = [other]
    await fake_server.push({"type": "config_changed"})
    await wait_for(hass, lambda: dev_reg.async_get_device_by_identifier(node, config_entry.entry_id) is None)


async def test_stale_devices_removed_at_start(hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry) -> None:
    """Devices left over from objects the server no longer knows go away when the entry loads."""
    config_entry.add_to_hass(hass)
    dev_reg = dr.async_get(hass)
    stale = dev_reg.async_get_or_create(
        config_entry_id=config_entry.entry_id,
        identifiers={(DOMAIN, f"{SERVER_ID}_room_alt")},
        name="Alter Raum",
    )
    assert await hass.config_entries.async_setup(config_entry.entry_id)
    await hass.async_block_till_done()
    assert dev_reg.async_get(stale.id) is None
    assert dev_reg.async_get_device_by_identifier(DEVICE, config_entry.entry_id)


async def test_manual_delete_only_for_gone_objects(hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry, hass_ws_client) -> None:
    """The device page offers Delete only for devices whose object is gone."""
    assert await async_setup_component(hass, "config", {})
    await setup(hass, fake_server, config_entry)
    dev_reg = dr.async_get(hass)
    live = dev_reg.async_get_device_by_identifier(DEVICE, config_entry.entry_id)
    client = await hass_ws_client(hass)
    await client.send_json(
        {"id": 1, "type": "config/device_registry/remove_config_entry", "config_entry_id": config_entry.entry_id, "device_id": live.id}
    )
    assert not (await client.receive_json())["success"]

    fake_server.snapshot["devices"][0]["id"] = "phone-neu"
    gone = dev_reg.async_get_or_create(
        config_entry_id=config_entry.entry_id, identifiers={(DOMAIN, f"{SERVER_ID}_device_weg")}, name="Weg"
    )
    await client.send_json(
        {"id": 2, "type": "config/device_registry/remove_config_entry", "config_entry_id": config_entry.entry_id, "device_id": gone.id}
    )
    assert (await client.receive_json())["success"]
    assert dev_reg.async_get(gone.id) is None
