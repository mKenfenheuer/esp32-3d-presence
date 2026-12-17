"""Digital Twin coupling: layout to the server, positions back to Digital Twin."""

from __future__ import annotations

import copy
from datetime import timedelta
from types import SimpleNamespace

from homeassistant.core import HomeAssistant
from homeassistant.helpers.dispatcher import async_dispatcher_send
from homeassistant.util import dt as dt_util
from pytest_homeassistant_custom_component.common import async_fire_time_changed

from .conftest import FakeBleLocServer
from .test_init import setup, wait_for

LAYOUT = {
    "revision": 7,
    "levels": [
        {
            "id": "lvl_eg",
            "name": "Erdgeschoss",
            "kind": "floor",
            "floor_id": "erdgeschoss",
            "elevation": 0,
            "height": 260,
            "elements": [
                {"id": "w1", "type": "wall", "x1": 0, "y1": 0, "x2": 800, "y2": 0, "thickness": 24},
                {"id": "r1", "type": "room", "points": [[0, 0], [800, 0], [800, 600], [0, 600]], "area_id": "kuche"},
                {"id": "s1", "type": "sensor", "x": 10, "y": 10},
            ],
        },
        {"id": "lvl_garden", "name": "Garten", "kind": "garden", "elevation": -5, "elements": []},
    ],
}


async def test_without_digital_twin(hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry, hass_ws_client) -> None:
    """Without Digital Twin the hub only reads the server's twin state and streams nothing."""
    await setup(hass, fake_server, config_entry)
    await wait_for(hass, lambda: fake_server.twin_requests)
    assert fake_server.twin_requests == [("GET", None)]

    client = await hass_ws_client(hass)
    await client.send_json({"id": 1, "type": "bleloc/twin/subscribe"})
    assert (await client.receive_json())["success"]
    event = await client.receive_json()
    assert event["event"] == {"devices": []}


async def test_layout_and_positions(hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry, hass_ws_client) -> None:
    """The layout goes to the server; positions come back in Digital Twin centimetres."""
    layout = copy.deepcopy(LAYOUT)
    hass.data["digital_twin"] = {"store": SimpleNamespace(data=layout)}
    await setup(hass, fake_server, config_entry)
    await wait_for(hass, lambda: fake_server.twin_requests)

    method, body = fake_server.twin_requests[0]
    assert method == "PUT"
    assert body["revision"] == 7
    # Gardens hold no rooms; sensors are no plan elements.
    assert [lvl["id"] for lvl in body["levels"]] == ["lvl_eg"]
    assert [el["type"] for el in body["levels"][0]["elements"]] == ["wall", "room"]
    assert body["levels"][0]["floor_id"] == "erdgeschoss"

    client = await hass_ws_client(hass)
    await client.send_json({"id": 1, "type": "bleloc/twin/subscribe"})
    assert (await client.receive_json())["success"]
    devices = (await client.receive_json())["event"]["devices"]
    assert len(devices) == 1
    phone = devices[0]
    assert phone["id"] == "phone-max"
    assert phone["level_id"] == "lvl_eg"
    # Origin (-300, -100) cm plus (3.21, 4.8) m.
    assert (phone["x"], phone["y"]) == (21.0, 380.0)
    assert phone["accuracy"] == 90
    assert phone["stale"] is False
    assert phone["entity_id"] and phone["entity_id"].startswith("device_tracker.")

    # A live position reaches Digital Twin within the stream interval.
    device = copy.deepcopy(fake_server.snapshot["devices"][0])
    device.update(x=5.0, y=1.0, confidence=0.1)
    await fake_server.push({"type": "device", "data": device})
    await hass.async_block_till_done()
    async_fire_time_changed(hass, dt_util.utcnow() + timedelta(seconds=1))
    phone = (await client.receive_json())["event"]["devices"][0]
    assert (phone["x"], phone["y"]) == (200.0, 0.0)
    assert phone["stale"] is True

    # A device on a floor Digital Twin does not know stays out.
    device.update(floor_id="og")
    await fake_server.push({"type": "device", "data": device})
    await hass.async_block_till_done()
    async_fire_time_changed(hass, dt_util.utcnow() + timedelta(seconds=2))
    assert (await client.receive_json())["event"]["devices"] == []

    # A save in Digital Twin sends the new revision; an unchanged one is skipped.
    async_dispatcher_send(hass, "digital_twin_updated", 7)
    await hass.async_block_till_done()
    assert len(fake_server.twin_requests) == 1
    layout["revision"] = 8
    async_dispatcher_send(hass, "digital_twin_updated", 8)
    await wait_for(hass, lambda: len(fake_server.twin_requests) == 2)
    assert fake_server.twin_requests[1][1]["revision"] == 8
