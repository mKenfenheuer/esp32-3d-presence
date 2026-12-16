"""Setup, entity and live update tests for BLE-Loc."""

from __future__ import annotations

import asyncio
from collections.abc import Callable
import copy
from ipaddress import ip_address
from unittest.mock import patch

import pytest

from homeassistant.config_entries import SOURCE_ZEROCONF, ConfigEntryState
from homeassistant.const import (
    STATE_HOME,
    STATE_NOT_HOME,
    STATE_OFF,
    STATE_ON,
    STATE_UNAVAILABLE,
)
from homeassistant.core import HomeAssistant
from homeassistant.data_entry_flow import FlowResultType
from homeassistant.exceptions import HomeAssistantError
from homeassistant.helpers import (
    area_registry as ar,
    device_registry as dr,
    entity_registry as er,
)
from homeassistant.helpers.service_info.zeroconf import ZeroconfServiceInfo

from .conftest import DOMAIN, SERVER_ID, FakeBleLocServer

TRACKER = "device_tracker.iphone_max"
ROOM = "sensor.iphone_max_room"
FLOOR = "sensor.iphone_max_floor"
OCCUPIED = "binary_sensor.kuche_occupied"
PERSONS = "sensor.kuche_persons"
NODE = "binary_sensor.kuche_ost_online"
IDENTIFY = "button.kuche_ost_identify"


@pytest.fixture(autouse=True)
def fast_reconnect():
    """Shorten the reconnect backoff."""
    with (
        patch("custom_components.bleloc.hub.RECONNECT_MIN", 0.05),
        patch("custom_components.bleloc.hub.RECONNECT_MAX", 0.2),
    ):
        yield


async def wait_for(
    hass: HomeAssistant, predicate: Callable[[], bool], timeout: float = 5
) -> None:
    """Poll until the predicate holds."""
    async with asyncio.timeout(timeout):
        while True:
            await hass.async_block_till_done()
            if predicate():
                return
            await asyncio.sleep(0.02)


def state(hass: HomeAssistant, entity_id: str) -> str | None:
    st = hass.states.get(entity_id)
    return st.state if st else None


async def setup(hass: HomeAssistant, fake_server: FakeBleLocServer, entry) -> None:
    entry.add_to_hass(hass)
    assert await hass.config_entries.async_setup(entry.entry_id)
    await hass.async_block_till_done()
    async with asyncio.timeout(5):
        await fake_server.connected.wait()
    await hass.async_block_till_done()


async def test_entities_from_snapshot(
    hass: HomeAssistant, fake_server, config_entry
) -> None:
    """All entity types exist with the snapshot values."""
    area = ar.async_get(hass).async_create("Küche")
    assert area.id == "kuche"
    await setup(hass, fake_server, config_entry)
    assert config_entry.state is ConfigEntryState.LOADED

    assert state(hass, TRACKER) == STATE_HOME
    assert hass.states.get(TRACKER).attributes["source_type"] == "bluetooth_le"
    room = hass.states.get(ROOM)
    assert room.state == "Küche"
    assert room.attributes["x"] == 3.21
    assert room.attributes["confidence"] == 0.82
    assert room.attributes["ha_area_id"] == "kuche"
    assert state(hass, FLOOR) == "EG"
    assert state(hass, OCCUPIED) == STATE_ON
    assert state(hass, PERSONS) == "1"
    assert state(hass, "binary_sensor.buro_occupied") == STATE_OFF
    assert state(hass, NODE) == STATE_ON

    ent_reg = er.async_get(hass)
    assert ent_reg.async_get(ROOM).unique_id == f"{SERVER_ID}_device_phone-max_room"

    dev_reg = dr.async_get(hass)
    server = dev_reg.async_get_device_by_identifier(
        (DOMAIN, SERVER_ID), config_entry.entry_id
    )
    assert server is not None and server.sw_version == "0.1.0"
    node = dev_reg.async_get_device_by_identifier(
        (DOMAIN, f"{SERVER_ID}_node_240ac4123456"), config_entry.entry_id
    )
    assert node.via_device_id == server.id
    assert node.sw_version == "0.1.0"
    # The room device lands in the area named by ha_area_id; ids stay unprefixed.
    room_dev = dev_reg.async_get_device_by_identifier(
        (DOMAIN, f"{SERVER_ID}_room_kueche"), config_entry.entry_id
    )
    assert room_dev.area_id == "kuche"
    assert ent_reg.async_get(OCCUPIED).device_id == room_dev.id


async def test_live_updates(hass: HomeAssistant, fake_server, config_entry) -> None:
    """Device, room and node messages update the states."""
    await setup(hass, fake_server, config_entry)

    device = copy.deepcopy(fake_server.snapshot["devices"][0])
    device.update(
        room_id="buero", room_name="Büro", floor_id="og", floor_name="OG", x=7.5
    )
    await fake_server.push({"type": "device", "data": device})
    await wait_for(hass, lambda: state(hass, ROOM) == "Büro")
    assert state(hass, FLOOR) == "OG"
    assert hass.states.get(ROOM).attributes["x"] == 7.5

    room = copy.deepcopy(fake_server.snapshot["rooms"][0])
    room.update(occupied=False, person_count=0, devices=[])
    await fake_server.push({"type": "room", "data": room})
    await wait_for(hass, lambda: state(hass, OCCUPIED) == STATE_OFF)
    assert state(hass, PERSONS) == "0"

    node = copy.deepcopy(fake_server.snapshot["nodes"][0])
    node["online"] = False
    await fake_server.push({"type": "node", "data": node})
    await wait_for(hass, lambda: state(hass, NODE) == STATE_OFF)

    device["home"] = False
    device.update(room_id=None, room_name=None, floor_id=None, floor_name=None)
    await fake_server.push({"type": "device", "data": device})
    await wait_for(hass, lambda: state(hass, TRACKER) == STATE_NOT_HOME)
    assert state(hass, ROOM) == "unknown"


async def test_new_and_removed_objects(
    hass: HomeAssistant, fake_server, config_entry
) -> None:
    """New ids create entities; removed ids become unavailable and can return."""
    await setup(hass, fake_server, config_entry)

    tag = {
        "id": "keys",
        "name": "Schlüssel",
        "kind": "item",
        "person": None,
        "icon": "mdi:key",
        "home": True,
        "room_id": "buero",
        "room_name": "Büro",
        "floor_id": "og",
        "floor_name": "OG",
    }
    await fake_server.push({"type": "device", "data": tag})
    await wait_for(hass, lambda: state(hass, "sensor.schlussel_room") == "Büro")
    assert state(hass, "device_tracker.schlussel") == STATE_HOME

    await fake_server.push(
        {"type": "removed", "data": {"kind": "device", "id": "keys"}}
    )
    await wait_for(
        hass, lambda: state(hass, "sensor.schlussel_room") == STATE_UNAVAILABLE
    )

    await fake_server.push({"type": "device", "data": tag})
    await wait_for(hass, lambda: state(hass, "sensor.schlussel_room") == "Büro")
    assert (
        len(
            [s for s in hass.states.async_entity_ids("sensor") if "schlussel_room" in s]
        )
        == 1
    )


async def test_config_changed_reloads_snapshot(
    hass: HomeAssistant, fake_server, config_entry
) -> None:
    """config_changed fetches /state and adds new rooms."""
    await setup(hass, fake_server, config_entry)
    fake_server.snapshot["rooms"].append(
        {
            "id": "garten",
            "name": "Garten",
            "floor_id": "eg",
            "ha_area_id": None,
            "occupied": False,
            "person_count": 0,
            "devices": [],
        }
    )
    await fake_server.push({"type": "config_changed"})
    await wait_for(
        hass, lambda: state(hass, "binary_sensor.garten_occupied") == STATE_OFF
    )


async def test_reconnect(hass: HomeAssistant, fake_server, config_entry) -> None:
    """Entities go unavailable on disconnect and recover after reconnect."""
    await setup(hass, fake_server, config_entry)
    assert fake_server.ws_connects == 1

    fake_server.accept_ws = False
    await fake_server.drop_clients()
    await wait_for(hass, lambda: state(hass, ROOM) == STATE_UNAVAILABLE)
    assert state(hass, TRACKER) == STATE_UNAVAILABLE
    assert state(hass, NODE) == STATE_UNAVAILABLE

    # A change while disconnected arrives with the snapshot of the next connection.
    fake_server.snapshot["devices"][0].update(room_id="buero", room_name="Büro")
    fake_server.accept_ws = True
    await wait_for(hass, lambda: state(hass, ROOM) == "Büro")
    assert state(hass, TRACKER) == STATE_HOME
    assert fake_server.ws_connects >= 2


async def test_setup_auth_failed(
    hass: HomeAssistant, fake_server, config_entry
) -> None:
    """A rejected key at setup starts reauth."""
    fake_server.api_key = "other"
    config_entry.add_to_hass(hass)
    assert not await hass.config_entries.async_setup(config_entry.entry_id)
    assert config_entry.state is ConfigEntryState.SETUP_ERROR
    flows = hass.config_entries.flow.async_progress_by_handler(DOMAIN)
    assert any(f["context"]["source"] == "reauth" for f in flows)


async def test_auth_failed_while_running(
    hass: HomeAssistant, fake_server, config_entry
) -> None:
    """A key revoked while connected starts reauth after the next reconnect."""
    await setup(hass, fake_server, config_entry)
    fake_server.api_key = "revoked"
    await fake_server.drop_clients()
    await wait_for(
        hass,
        lambda: any(
            f["context"]["source"] == "reauth"
            for f in hass.config_entries.flow.async_progress_by_handler(DOMAIN)
        ),
    )
    assert state(hass, ROOM) == STATE_UNAVAILABLE


async def test_setup_not_ready(hass: HomeAssistant, config_entry, fake_server) -> None:
    """An unreachable server retries later."""
    await fake_server.server.close()
    config_entry.add_to_hass(hass)
    await hass.config_entries.async_setup(config_entry.entry_id)
    assert config_entry.state is ConfigEntryState.SETUP_RETRY


async def test_unload(hass: HomeAssistant, fake_server, config_entry) -> None:
    """Unloading closes the WebSocket."""
    await setup(hass, fake_server, config_entry)
    assert await hass.config_entries.async_unload(config_entry.entry_id)
    await hass.async_block_till_done()
    assert config_entry.state is ConfigEntryState.NOT_LOADED
    async with asyncio.timeout(5):
        while fake_server.clients:
            await asyncio.sleep(0.02)


async def test_identify_button(hass: HomeAssistant, fake_server, config_entry) -> None:
    """The button asks the server to make the node blink; errors reach the user."""
    await setup(hass, fake_server, config_entry)
    assert state(hass, IDENTIFY) is not None and state(hass, IDENTIFY) != STATE_UNAVAILABLE

    await hass.services.async_call(
        "button", "press", {"entity_id": IDENTIFY}, blocking=True
    )
    assert fake_server.identify_requests == [("240ac4123456", "10")]

    fake_server.identify_status = 504
    with pytest.raises(HomeAssistantError, match="offline"):
        await hass.services.async_call(
            "button", "press", {"entity_id": IDENTIFY}, blocking=True
        )


async def test_identify_button_unavailable_when_node_offline(
    hass: HomeAssistant, fake_server, config_entry
) -> None:
    """An offline node cannot blink, so its button is unavailable."""
    fake_server.snapshot["nodes"][0]["online"] = False
    await setup(hass, fake_server, config_entry)
    assert state(hass, IDENTIFY) == STATE_UNAVAILABLE


def _node_discovery(node_id: str) -> ZeroconfServiceInfo:
    return ZeroconfServiceInfo(
        ip_address=ip_address("127.0.0.1"),
        ip_addresses=[ip_address("127.0.0.1")],
        hostname=f"bleloc-{node_id}.local.",
        name=f"bleloc-{node_id}._bleloc-node._tcp.local.",
        port=80,
        type="_bleloc-node._tcp.local.",
        properties={"id": node_id, "adopted": "0", "board": "esp32", "fw": "0.2.1"},
    )


async def test_discovery_of_online_node_is_dropped(
    hass: HomeAssistant, fake_server, config_entry
) -> None:
    """A stale mDNS record with adopted=0 does not offer a connected node."""
    await setup(hass, fake_server, config_entry)
    result = await hass.config_entries.flow.async_init(
        DOMAIN,
        context={"source": SOURCE_ZEROCONF},
        data=_node_discovery("240ac4123456"),
    )
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "already_adopted"


async def test_node_coming_online_closes_its_card(
    hass: HomeAssistant, fake_server, config_entry
) -> None:
    """A card opened before the node connected disappears once it is online."""
    fake_server.snapshot["nodes"][0]["online"] = False
    await setup(hass, fake_server, config_entry)
    result = await hass.config_entries.flow.async_init(
        DOMAIN,
        context={"source": SOURCE_ZEROCONF},
        data=_node_discovery("240ac4123456"),
    )
    assert result["type"] is FlowResultType.FORM
    assert hass.config_entries.flow.async_progress_by_handler(DOMAIN)

    node = copy.deepcopy(fake_server.snapshot["nodes"][0])
    node["online"] = True
    await fake_server.push({"type": "node", "data": node})
    await wait_for(
        hass, lambda: not hass.config_entries.flow.async_progress_by_handler(DOMAIN)
    )
