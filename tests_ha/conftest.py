"""Fixtures: a fake BLE-Loc server that speaks docs/api.md."""

from __future__ import annotations

import asyncio
import copy
import json
from pathlib import Path
import sys
from typing import Any

from aiohttp import WSMsgType, web
from aiohttp.test_utils import TestServer
import pytest

# Make the repository's custom_components/bleloc importable. The test plugin
# already imported its own custom_components package, so extend its path.
_REPO = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(_REPO))
import custom_components  # noqa: E402

if str(_REPO / "custom_components") not in list(custom_components.__path__):
    custom_components.__path__.append(str(_REPO / "custom_components"))

from homeassistant.const import CONF_API_KEY, CONF_HOST, CONF_PORT  # noqa: E402
from pytest_homeassistant_custom_component.common import MockConfigEntry  # noqa: E402

pytest_plugins = "pytest_homeassistant_custom_component"

DOMAIN = "bleloc"
API_KEY = "test-key"
SERVER_ID = "c0ffee12"

SNAPSHOT: dict[str, Any] = {
    "server": {"id": SERVER_ID, "name": "BLE-Loc Test", "version": "0.1.0"},
    "floors": [
        {"id": "eg", "name": "EG", "level": 0, "ha_floor_id": None},
        {"id": "og", "name": "OG", "level": 1, "ha_floor_id": None},
    ],
    "rooms": [
        {
            "id": "kueche",
            "name": "Küche",
            "floor_id": "eg",
            "ha_area_id": "kuche",
            "occupied": True,
            "person_count": 1,
            "devices": ["phone-max"],
        },
        {
            "id": "buero",
            "name": "Büro",
            "floor_id": "og",
            "ha_area_id": None,
            "occupied": False,
            "person_count": 0,
            "devices": [],
        },
    ],
    "devices": [
        {
            "id": "phone-max",
            "name": "iPhone Max",
            "kind": "person",
            "person": "Max",
            "icon": "mdi:cellphone",
            "home": True,
            "room_id": "kueche",
            "room_name": "Küche",
            "ha_area_id": "kuche",
            "floor_id": "eg",
            "floor_name": "EG",
            "x": 3.21,
            "y": 4.8,
            "z": 1.0,
            "uncertainty": 0.9,
            "confidence": 0.82,
            "last_seen": "2026-12-16T18:04:11.231Z",
        }
    ],
    "nodes": [
        {
            "id": "240ac4123456",
            "name": "Küche Ost",
            "room_id": "kueche",
            "online": True,
            "firmware": "0.1.0",
            "wifi_rssi": -54,
            "last_seen": "2026-12-16T18:04:11.231Z",
        }
    ],
}


SITE: dict[str, Any] = {
    "floors": [
        {
            "id": "eg",
            "name": "Erdgeschoss",
            "level": 0,
            "elevation": 0,
            "width": 10,
            "depth": 8,
            "ha_floor_id": None,
            "pixels_per_metre": 50,
            "plan": {"url": "/api/v1/plans/eg?v=plan-1.png", "width": 10, "height": 8},
            "rooms": [{"id": "kueche", "name": "Küche", "ha_area_id": None, "polygon": [[0, 0], [4, 0], [4, 4], [0, 4]]}],
            "walls": [],
            "zones": [],
        }
    ],
    "nodes": [{"id": "aabbccddeeff", "name": "Küche Ost", "floor_id": "eg", "x": 1, "y": 2, "z": 1.2, "online": True}],
}


class FakeBleLocServer:
    """In-process HTTP + WebSocket server on 127.0.0.1."""

    def __init__(self) -> None:
        self.snapshot = copy.deepcopy(SNAPSHOT)
        self.api_key = API_KEY
        self.accept_ws = True
        self.clients: list[web.WebSocketResponse] = []
        self.ws_connects = 0
        self.connected = asyncio.Event()
        self.adopt_requests: list[tuple[str, dict[str, Any]]] = []
        self.adopt_status = 200
        self.adopted_keys: dict[str, str] = {}
        self.identify_requests: list[tuple[str, str]] = []
        self.identify_status = 200
        self.site: dict[str, Any] = copy.deepcopy(SITE)
        self.discovered: list[dict[str, Any]] = []
        self.position_requests: list[tuple[str, dict[str, Any]]] = []
        self.update_requests: list[str] = []
        self.discovered_adopt_requests: list[dict[str, Any]] = []
        self.discovered_adopt_error: str | None = None
        self.setup_log: list[tuple[str, Any]] = []
        self.registry_pushes: list[dict[str, Any]] = []
        self.trackers: list[dict[str, Any]] = []
        self.sound_requests: list[str] = []
        self.twin_requests: list[tuple[str, Any]] = []
        self.twin: dict[str, Any] = {"active": False, "revision": None, "origin": None, "floors": []}
        app = web.Application()
        app.router.add_get("/api/v1/info", self._info)
        app.router.add_get("/api/v1/state", self._state)
        app.router.add_get("/api/v1/ws", self._ws)
        app.router.add_post("/api/v1/nodes/{id}/adopt", self._adopt)
        app.router.add_post("/api/v1/nodes/{id}/identify", self._identify)
        app.router.add_post("/api/v1/nodes/{id}/update", self._update)
        app.router.add_put("/api/v1/nodes/{id}/position", self._position)
        app.router.add_get("/api/v1/site", self._site)
        app.router.add_get("/api/v1/plans/{floor}", self._plan)
        app.router.add_get("/api/v1/discovered", self._discovered)
        app.router.add_post("/api/v1/discovered/adopt", self._discovered_adopt)
        app.router.add_put("/api/v1/ha/registry", self._ha_registry)
        app.router.add_route("*", "/api/v1/setup/scan", self._setup_scan)
        app.router.add_get("/api/v1/setup/candidates", self._setup_candidates)
        app.router.add_post("/api/v1/setup", self._setup_start)
        app.router.add_route("*", "/api/v1/setup/{id}", self._setup_one)
        app.router.add_get("/api/v1/trackers", self._trackers)
        app.router.add_post("/api/v1/trackers/{id}/sound", self._tracker_sound)
        app.router.add_route("*", "/api/v1/twin", self._twin)
        self.server = TestServer(app, host="127.0.0.1")

    @property
    def host(self) -> str:
        return "127.0.0.1"

    @property
    def port(self) -> int:
        assert self.server.port is not None
        return self.server.port

    def _authorized(self, request: web.Request) -> bool:
        return request.headers.get("Authorization") == f"Bearer {self.api_key}"

    async def _trackers(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        return web.json_response(self.trackers)

    async def _tracker_sound(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        self.sound_requests.append(request.match_info["id"])
        return web.json_response({"ok": True, "status": "started"})

    async def _twin(self, request: web.Request) -> web.Response:
        """Digital Twin import: each level becomes a floor named after it."""
        if not self._authorized(request):
            return web.Response(status=401)
        body = await request.json() if request.method == "PUT" else None
        self.twin_requests.append((request.method, body))
        if request.method == "PUT":
            self.twin = {
                "active": True,
                "revision": body["revision"],
                "origin": {"x": -300, "y": -100},
                "floors": [
                    {"id": "eg", "level_id": lvl["id"], "name": lvl["name"]}
                    for lvl in body["levels"][:1]
                ],
            }
        return web.json_response(self.twin)

    async def _info(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        return web.json_response(self.snapshot["server"])

    async def _state(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        return web.json_response(self.snapshot)

    async def _adopt(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        if self.adopt_status != 200:
            return web.json_response({"error": "boom"}, status=self.adopt_status)
        node_id = request.match_info["id"].replace(":", "").lower()
        body = await request.json() if request.can_read_body else {}
        self.adopt_requests.append((node_id, body))
        created = node_id not in self.adopted_keys
        key = f"{len(self.adopt_requests):02x}" * 32
        self.adopted_keys[node_id] = key
        return web.json_response(
            {"id": node_id, "key": key, "created": created, "udp_port": 47900}
        )

    async def _identify(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        if self.identify_status != 200:
            return web.json_response(
                {"error": "The node is offline or did not answer."},
                status=self.identify_status,
            )
        seconds = request.query.get("seconds", "10")
        self.identify_requests.append((request.match_info["id"], seconds))
        return web.json_response({"ok": True, "seconds": int(seconds)})

    async def _update(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        self.update_requests.append(request.match_info["id"])
        return web.json_response({"ok": True, "version": "9.9.9"}, status=202)

    async def _position(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        body = await request.json()
        self.position_requests.append((request.match_info["id"], body))
        return web.json_response({"ok": True})

    async def _site(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        return web.json_response(self.site)

    async def _plan(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        if request.match_info["floor"] != "eg":
            return web.Response(status=404)
        return web.Response(body=b"<svg/>", content_type="image/svg+xml")

    async def _discovered(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        return web.json_response(self.discovered)

    async def _discovered_adopt(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        body = await request.json()
        self.discovered_adopt_requests.append(body)
        if self.discovered_adopt_error:
            return web.json_response({"error": self.discovered_adopt_error}, status=409)
        return web.json_response({"ok": True, "id": "a0b1c2d3e4f5"})

    async def _ha_registry(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        self.registry_pushes.append(await request.json())
        return web.json_response({"ok": True})

    async def _setup_scan(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        self.setup_log.append(("scan", request.method))
        return web.json_response({"ok": True})

    async def _setup_candidates(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        candidate = {"id": "rpa:5a1122334455", "label": "iPhone", "name": "iPhone", "vendor": "Apple",
                     "kind": "private", "method": "pair", "can_phone_pair": True, "rssi": -58.0,
                     "node_id": "aabbccddeeff", "node_name": "Küche"}
        return web.json_response({"active": True, "candidates": [candidate]})

    async def _setup_start(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        body = await request.json()
        self.setup_log.append(("start", body))
        if body["candidate_id"] != "rpa:5a1122334455":
            return web.json_response({"error": "Das Gerät ist nicht mehr in Reichweite."}, status=409)
        return web.json_response({"id": "s1", "state": "waiting", "method": "pair", "node_name": "Küche"})

    async def _setup_one(self, request: web.Request) -> web.Response:
        if not self._authorized(request):
            return web.Response(status=401)
        self.setup_log.append((request.method, request.match_info["id"]))
        if request.method == "DELETE":
            return web.json_response({"ok": True})
        return web.json_response({"id": "s1", "state": "done", "device_id": "iphone", "device_name": "iPhone"})

    async def _ws(self, request: web.Request) -> web.StreamResponse:
        if not self._authorized(request):
            return web.Response(status=401)
        if not self.accept_ws:
            return web.Response(status=503)
        ws = web.WebSocketResponse()
        await ws.prepare(request)
        self.ws_connects += 1
        self.clients.append(ws)
        await ws.send_str(json.dumps({"type": "snapshot", "data": self.snapshot}))
        self.connected.set()
        try:
            async for msg in ws:
                if msg.type == WSMsgType.ERROR:
                    break
        finally:
            if ws in self.clients:
                self.clients.remove(ws)
        return ws

    async def push(self, message: dict[str, Any]) -> None:
        """Send a message to all connected clients."""
        for ws in list(self.clients):
            await ws.send_str(json.dumps(message))

    async def drop_clients(self) -> None:
        """Close all live connections."""
        self.connected.clear()
        for ws in list(self.clients):
            await ws.close()
        self.clients.clear()


class FakeNode:
    """In-process stand-in for the HTTP adoption endpoint of an unadopted node."""

    def __init__(self) -> None:
        self.requests: list[dict[str, str]] = []
        self.status = 200
        self.error = ""
        self.bare_400 = 0  # answers with a plain 400, like an httpd that lost the body
        app = web.Application()
        app.router.add_post("/api/adopt", self._adopt)
        self.server = TestServer(app, host="127.0.0.1")

    @property
    def host(self) -> str:
        return "127.0.0.1"

    @property
    def port(self) -> int:
        assert self.server.port is not None
        return self.server.port

    async def _adopt(self, request: web.Request) -> web.Response:
        if self.bare_400:
            self.bare_400 -= 1
            return web.Response(status=400, text="Bad Request")
        if request.content_type != "application/x-www-form-urlencoded":
            return web.json_response({"ok": False, "error": "form"}, status=400)
        self.requests.append(dict(await request.post()))
        if self.status != 200:
            return web.json_response(
                {"ok": False, "error": self.error}, status=self.status
            )
        return web.json_response({"ok": True})


@pytest.fixture(autouse=True)
def auto_enable_custom_integrations(enable_custom_integrations):
    """Load custom_components/bleloc in every test."""
    return


@pytest.fixture(autouse=True)
def auto_mock_bluetooth(mock_bluetooth):
    """The integration depends on bluetooth_adapters; mock adapters and scanner."""
    return


@pytest.fixture(autouse=True)
def allow_localhost_sockets(socket_enabled):
    """Allow TCP sockets; connections stay limited to 127.0.0.1."""
    return


@pytest.fixture
async def fake_server(allow_localhost_sockets):
    """Start the fake server."""
    server = FakeBleLocServer()
    await server.server.start_server()
    yield server
    await server.drop_clients()
    await server.server.close()


@pytest.fixture
def config_entry(fake_server: FakeBleLocServer) -> MockConfigEntry:
    """Config entry pointing at the fake server."""
    return MockConfigEntry(
        domain=DOMAIN,
        title="BLE-Loc Test",
        unique_id=SERVER_ID,
        data={
            CONF_HOST: fake_server.host,
            CONF_PORT: fake_server.port,
            CONF_API_KEY: API_KEY,
        },
    )


@pytest.fixture
async def fake_node(allow_localhost_sockets):
    """Start the fake node."""
    node = FakeNode()
    await node.server.start_server()
    yield node
    await node.server.close()
