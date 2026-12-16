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
