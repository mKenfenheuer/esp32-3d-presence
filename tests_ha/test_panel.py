"""Tests for the sidebar panel: WebSocket commands and the plan view."""

from __future__ import annotations

import asyncio
from http import HTTPStatus

from homeassistant.core import HomeAssistant

from .conftest import FakeBleLocServer
from .test_init import setup, wait_for


async def test_panel_registered(hass: HomeAssistant, fake_server, config_entry) -> None:
    """Setting up an entry adds the BLE-Loc sidebar entry; unloading removes it."""
    await setup(hass, fake_server, config_entry)
    panels = hass.data["frontend_panels"]
    assert "ble-loc" in panels
    assert panels["ble-loc"].config["_panel_custom"]["name"] == "bleloc-panel"

    assert await hass.config_entries.async_unload(config_entry.entry_id)
    await hass.async_block_till_done()
    assert "ble-loc" not in hass.data["frontend_panels"]


async def test_state(hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry, hass_ws_client) -> None:
    """bleloc/state combines site, live state and discovered nodes."""
    fake_server.discovered = [{"id": "a0b1c2d3e4f5", "address": "10.0.0.7", "port": 80}]
    await setup(hass, fake_server, config_entry)
    client = await hass_ws_client(hass)

    await client.send_json_auto_id({"type": "bleloc/entries"})
    msg = await client.receive_json()
    assert msg["result"] == [{"entry_id": config_entry.entry_id, "title": "BLE-Loc Test", "connected": True}]

    await client.send_json_auto_id({"type": "bleloc/state"})
    msg = await client.receive_json()
    assert msg["success"], msg
    result = msg["result"]
    assert result["is_admin"] is True
    assert result["connected"] is True
    assert result["discovered"][0]["id"] == "a0b1c2d3e4f5"
    assert result["state"]["server"]["id"] == fake_server.snapshot["server"]["id"]
    floor = result["site"]["floors"][0]
    assert floor["plan_path"] == f"/api/bleloc/{config_entry.entry_id}/plan/eg?v=plan-1.png"


async def test_node_commands(hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry, hass_ws_client) -> None:
    """Position, identify and update go to the server."""
    await setup(hass, fake_server, config_entry)
    client = await hass_ws_client(hass)

    await client.send_json_auto_id(
        {"type": "bleloc/node/position", "node_id": "aabbccddeeff", "floor_id": "eg", "x": 2.5, "y": 3, "z": 2.2}
    )
    assert (await client.receive_json())["success"]
    assert fake_server.position_requests == [
        ("aabbccddeeff", {"floor_id": "eg", "x": 2.5, "y": 3.0, "z": 2.2})
    ]

    await client.send_json_auto_id({"type": "bleloc/node/position", "node_id": "aabbccddeeff", "floor_id": None})
    assert (await client.receive_json())["success"]
    assert fake_server.position_requests[-1] == ("aabbccddeeff", {"floor_id": None, "x": None, "y": None, "z": None})

    await client.send_json_auto_id({"type": "bleloc/node/identify", "node_id": "aabbccddeeff"})
    assert (await client.receive_json())["success"]
    assert fake_server.identify_requests == [("aabbccddeeff", "10")]

    await client.send_json_auto_id({"type": "bleloc/node/update", "node_id": "aabbccddeeff"})
    msg = await client.receive_json()
    assert msg["result"]["version"] == "9.9.9"
    assert fake_server.update_requests == ["aabbccddeeff"]


async def test_adopt(hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry, hass_ws_client) -> None:
    """Adoption forwards host, name and password; server errors come back as text."""
    await setup(hass, fake_server, config_entry)
    client = await hass_ws_client(hass)

    await client.send_json_auto_id(
        {"type": "bleloc/node/adopt", "host": "10.0.0.7", "port": 80, "name": "Flur", "admin": "pw"}
    )
    msg = await client.receive_json()
    assert msg["result"]["id"] == "a0b1c2d3e4f5"
    assert fake_server.discovered_adopt_requests == [{"host": "10.0.0.7", "port": 80, "name": "Flur", "admin": "pw"}]

    fake_server.discovered_adopt_error = "Am Knoten ist ein Admin-Passwort gesetzt."
    await client.send_json_auto_id({"type": "bleloc/node/adopt", "host": "10.0.0.7"})
    msg = await client.receive_json()
    assert not msg["success"]
    assert msg["error"]["code"] == "bleloc_error"
    assert "Admin-Passwort" in msg["error"]["message"]


async def test_device_setup(hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry, hass_ws_client) -> None:
    """The add-device wizard: scan, candidates, start, status, cancel."""
    await setup(hass, fake_server, config_entry)
    client = await hass_ws_client(hass)

    async def call(**msg):
        await client.send_json_auto_id(msg)
        return await client.receive_json()

    assert (await call(type="bleloc/setup/scan", active=True))["success"]
    result = (await call(type="bleloc/setup/candidates"))["result"]
    assert result["active"] is True
    assert result["candidates"][0]["method"] == "pair"

    msg = await call(type="bleloc/setup/start", candidate_id="rpa:5a1122334455", name="iPhone", kind="person", person="Max")
    assert msg["result"]["state"] == "waiting"
    assert (await call(type="bleloc/setup/status", setup_id="s1"))["result"]["state"] == "done"
    assert (await call(type="bleloc/setup/cancel", setup_id="s1"))["success"]
    assert (await call(type="bleloc/setup/scan", active=False))["success"]

    msg = await call(type="bleloc/setup/start", candidate_id="rpa:000000000000")
    assert msg["error"]["code"] == "bleloc_error"
    assert "Reichweite" in msg["error"]["message"]

    msg = await call(type="bleloc/setup/start", candidate_id="x", kind="robot")
    assert not msg["success"]

    assert fake_server.setup_log == [
        ("scan", "POST"),
        ("start", {"candidate_id": "rpa:5a1122334455", "name": "iPhone", "kind": "person", "person": "Max"}),
        ("GET", "s1"),
        ("DELETE", "s1"),
        ("scan", "DELETE"),
        ("start", {"candidate_id": "rpa:000000000000"}),
    ]


async def test_non_admin_cannot_change(
    hass: HomeAssistant, fake_server, config_entry, hass_ws_client, hass_read_only_access_token
) -> None:
    """Users without admin rights see the map but cannot move or adopt nodes."""
    await setup(hass, fake_server, config_entry)
    client = await hass_ws_client(hass, hass_read_only_access_token)

    await client.send_json_auto_id({"type": "bleloc/state"})
    msg = await client.receive_json()
    assert msg["success"]
    assert msg["result"]["is_admin"] is False

    await client.send_json_auto_id({"type": "bleloc/node/position", "node_id": "aabbccddeeff", "floor_id": None})
    msg = await client.receive_json()
    assert msg["error"]["code"] == "unauthorized"
    assert fake_server.position_requests == []

    await client.send_json_auto_id({"type": "bleloc/setup/scan", "active": True})
    msg = await client.receive_json()
    assert msg["error"]["code"] == "unauthorized"
    assert fake_server.setup_log == []


async def test_subscribe(hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry, hass_ws_client) -> None:
    """Live messages of the server reach the panel."""
    await setup(hass, fake_server, config_entry)
    client = await hass_ws_client(hass)
    await client.send_json_auto_id({"type": "bleloc/subscribe"})
    msg = await client.receive_json()
    assert msg["success"]
    sub_id = msg["id"]

    node = {**fake_server.snapshot["nodes"][0], "online": False}
    await fake_server.push({"type": "node", "data": node})
    async with asyncio.timeout(5):
        event = await client.receive_json()
    assert event["id"] == sub_id
    assert event["event"] == {"type": "node", "data": node}

    await client.send_json_auto_id({"type": "unsubscribe_events", "subscription": sub_id})
    assert (await client.receive_json())["success"]
    hub = config_entry.runtime_data
    await wait_for(hass, lambda: not hub._listeners)


async def test_plan_view(hass: HomeAssistant, fake_server, config_entry, hass_client) -> None:
    """The plan image comes through Home Assistant with the entry's API key."""
    await setup(hass, fake_server, config_entry)
    client = await hass_client()
    resp = await client.get(f"/api/bleloc/{config_entry.entry_id}/plan/eg")
    assert resp.status == HTTPStatus.OK
    assert await resp.read() == b"<svg/>"
    resp = await client.get(f"/api/bleloc/{config_entry.entry_id}/plan/og")
    assert resp.status == HTTPStatus.NOT_FOUND


async def test_static_frontend(hass: HomeAssistant, fake_server, config_entry, hass_client) -> None:
    """The panel module and its imports are served."""
    await setup(hass, fake_server, config_entry)
    client = await hass_client()
    for name in ("bleloc-panel.js", "styles.js", "icons.js"):
        resp = await client.get(f"/bleloc_static/{name}")
        assert resp.status == HTTPStatus.OK, name


async def test_trackers(hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry, hass_ws_client) -> None:
    """Tracker list and sound through the panel; alert event and sensor in Home Assistant."""
    events = []
    hass.bus.async_listen("bleloc_unknown_tracker", events.append)
    fake_server.trackers = [
        {"id": "fmdn:4a0000000001", "network": "google", "type": "findhub", "alert": True, "present": True, "room_name": "Küche"},
        {"id": "findmy:d1a2b3c4d5e6", "network": "apple", "type": "airtag", "alert": False, "present": True},
    ]
    await setup(hass, fake_server, config_entry)
    await wait_for(hass, lambda: hass.states.get("sensor.ble_loc_test_unknown_trackers") is not None
                   and hass.states.get("sensor.ble_loc_test_unknown_trackers").state == "1")
    state = hass.states.get("sensor.ble_loc_test_unknown_trackers")
    assert state.attributes["present"] == 2
    assert state.attributes["trackers"][0]["room"] == "Küche"
    assert len(events) == 1 and events[0].data["tracker_id"] == "fmdn:4a0000000001"

    # The same alert fires once; a new list without it clears it.
    hub = config_entry.runtime_data
    hub.async_set_trackers(fake_server.trackers)
    assert len(events) == 1
    hub.async_set_trackers([])
    await hass.async_block_till_done()
    assert hass.states.get("sensor.ble_loc_test_unknown_trackers").state == "0"

    client = await hass_ws_client(hass)
    await client.send_json_auto_id({"type": "bleloc/trackers"})
    msg = await client.receive_json()
    assert msg["result"][1]["type"] == "airtag"
    await client.send_json_auto_id({"type": "bleloc/tracker/sound", "tracker_id": "findmy:d1a2b3c4d5e6"})
    msg = await client.receive_json()
    assert msg["result"]["status"] == "started"
    assert fake_server.sound_requests == ["findmy:d1a2b3c4d5e6"]
