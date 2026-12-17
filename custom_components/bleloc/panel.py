"""Sidebar panel: a native Home Assistant page for the live map, nodes and devices.

The panel (frontend/bleloc-panel.js) talks only to Home Assistant: the WebSocket
commands below forward to the BLE-Loc server with the API key of the config
entry, and plan images come through an authenticated view. The browser never
needs to reach the server itself, so the panel works over remote access and in
the Companion app.
"""

from __future__ import annotations

from urllib.parse import quote

import logging
from pathlib import Path
from typing import Any

from aiohttp import web
import voluptuous as vol

from homeassistant.components import frontend, panel_custom, websocket_api
from homeassistant.components.http import HomeAssistantView, StaticPathConfig
from homeassistant.config_entries import ConfigEntryState
from homeassistant.core import HomeAssistant, callback
from homeassistant.helpers.http import KEY_HASS

from .api import BleLocError
from .const import DOMAIN

_LOGGER = logging.getLogger(__name__)

PANEL_URL_PATH = "ble-loc"
PANEL_COMPONENT = "bleloc-panel"
STATIC_URL = "/bleloc_static"
FRONTEND_DIR = Path(__file__).parent / "frontend"
DATA_PANEL = f"{DOMAIN}_panel"


async def async_setup_panel_backend(hass: HomeAssistant) -> None:
    """Register static files, WebSocket commands and the plan view (once)."""
    await hass.http.async_register_static_paths(
        [StaticPathConfig(STATIC_URL, str(FRONTEND_DIR), False)]
    )
    hass.http.register_view(BleLocPlanView())
    for command in (
        ws_entries,
        ws_state,
        ws_subscribe,
        ws_node_position,
        ws_node_identify,
        ws_node_update,
        ws_node_adopt,
        ws_discovered,
        ws_setup_scan,
        ws_setup_candidates,
        ws_setup_start,
        ws_setup_status,
        ws_setup_cancel,
        ws_trackers,
        ws_tracker_sound,
    ):
        websocket_api.async_register_command(hass, command)


async def async_register_panel(hass: HomeAssistant, version: str) -> None:
    """Add the sidebar entry; one panel serves all BLE-Loc servers."""
    if hass.data.get(DATA_PANEL):
        return
    hass.data[DATA_PANEL] = True
    await panel_custom.async_register_panel(
        hass,
        frontend_url_path=PANEL_URL_PATH,
        webcomponent_name=PANEL_COMPONENT,
        sidebar_title="BLE-Loc",
        sidebar_icon="mdi:map-marker-radius",
        module_url=f"{STATIC_URL}/bleloc-panel.js?v={version}",
        require_admin=False,
        config={"version": version},
    )


@callback
def async_remove_panel(hass: HomeAssistant) -> None:
    """Remove the sidebar entry when the last server goes."""
    if not hass.data.pop(DATA_PANEL, False):
        return
    frontend.async_remove_panel(hass, PANEL_URL_PATH)


def _loaded_entries(hass: HomeAssistant) -> list[Any]:
    return [
        e
        for e in hass.config_entries.async_entries(DOMAIN)
        if e.state is ConfigEntryState.LOADED
    ]


def _hub(hass: HomeAssistant, entry_id: str | None):
    entries = _loaded_entries(hass)
    entry = next((e for e in entries if e.entry_id == entry_id), None)
    if entry is None and not entry_id and entries:
        entry = entries[0]
    if entry is None:
        raise BleLocError("BLE-Loc server not found or not loaded")
    return entry.runtime_data


def _web_ui(hass: HomeAssistant, hub: Any) -> str | None:
    """Link to the classic web UI: the app's ingress page or the server itself."""
    if hub.entry.source == "hassio":
        try:
            from homeassistant.components.hassio import get_addons_info  # noqa: PLC0415

            for slug, info in (get_addons_info(hass) or {}).items():
                if slug.endswith("_bleloc") or (info or {}).get("name") == "BLE-Loc":
                    return f"/hassio/ingress/{slug}"
        except ImportError:
            pass
        return None
    return hub.client.base_url


def _plan_path(entry_id: str, floor: dict[str, Any]) -> str | None:
    plan = floor.get("plan")
    if not plan:
        return None
    url = str(plan.get("url") or "")
    version = url.split("?v=", 1)[1] if "?v=" in url else ""
    return f"/api/bleloc/{entry_id}/plan/{floor['id']}?v={version}"


async def _run(connection: websocket_api.ActiveConnection, msg: dict, coro) -> None:
    try:
        result = await coro
    except BleLocError as err:
        connection.send_error(msg["id"], "bleloc_error", str(err))
        return
    connection.send_result(msg["id"], result)


@websocket_api.websocket_command({vol.Required("type"): "bleloc/entries"})
@callback
def ws_entries(hass: HomeAssistant, connection, msg: dict) -> None:
    """List the loaded BLE-Loc servers."""
    connection.send_result(
        msg["id"],
        [
            {"entry_id": e.entry_id, "title": e.title, "connected": e.runtime_data.connected}
            for e in _loaded_entries(hass)
        ],
    )


@websocket_api.websocket_command(
    {vol.Required("type"): "bleloc/state", vol.Optional("entry_id"): str}
)
@websocket_api.async_response
async def ws_state(hass: HomeAssistant, connection, msg: dict) -> None:
    """Site geometry, live objects and nodes waiting for adoption."""

    async def load() -> dict[str, Any]:
        hub = _hub(hass, msg.get("entry_id"))
        site = await hub.client.async_request("GET", "/site")
        state = await hub.client.async_request("GET", "/state")
        try:
            discovered = await hub.client.async_request("GET", "/discovered")
        except BleLocError:
            discovered = []  # server before 0.2.3
        for floor in site.get("floors") or []:
            floor["plan_path"] = _plan_path(hub.entry.entry_id, floor)
        return {
            "entry_id": hub.entry.entry_id,
            "title": hub.entry.title,
            "connected": hub.connected,
            "is_admin": connection.user.is_admin,
            "web_ui": _web_ui(hass, hub),
            "site": site,
            "state": state,
            "discovered": discovered,
        }

    await _run(connection, msg, load())


@websocket_api.websocket_command(
    {vol.Required("type"): "bleloc/subscribe", vol.Optional("entry_id"): str}
)
@callback
def ws_subscribe(hass: HomeAssistant, connection, msg: dict) -> None:
    """Forward the live messages of the server (device, node, room, config_changed)."""
    try:
        hub = _hub(hass, msg.get("entry_id"))
    except BleLocError as err:
        connection.send_error(msg["id"], "bleloc_error", str(err))
        return

    @callback
    def forward(message: dict[str, Any]) -> None:
        connection.send_message(websocket_api.event_message(msg["id"], message))

    connection.subscriptions[msg["id"]] = hub.async_add_listener(forward)
    connection.send_result(msg["id"])


@websocket_api.websocket_command(
    {
        vol.Required("type"): "bleloc/node/position",
        vol.Optional("entry_id"): str,
        vol.Required("node_id"): str,
        vol.Required("floor_id"): vol.Any(None, str),
        vol.Optional("x"): vol.Any(None, vol.Coerce(float)),
        vol.Optional("y"): vol.Any(None, vol.Coerce(float)),
        vol.Optional("z"): vol.Any(None, vol.Coerce(float)),
    }
)
@websocket_api.require_admin
@websocket_api.async_response
async def ws_node_position(hass: HomeAssistant, connection, msg: dict) -> None:
    """Place a node on a floor, move it, change its height or take it off the plan."""
    body = {k: msg.get(k) for k in ("floor_id", "x", "y", "z")}
    hub = _hub(hass, msg.get("entry_id"))
    await _run(
        connection,
        msg,
        hub.client.async_request("PUT", f"/nodes/{msg['node_id']}/position", body),
    )


@websocket_api.websocket_command(
    {
        vol.Required("type"): "bleloc/node/identify",
        vol.Optional("entry_id"): str,
        vol.Required("node_id"): str,
    }
)
@websocket_api.async_response
async def ws_node_identify(hass: HomeAssistant, connection, msg: dict) -> None:
    """Let the LED of a node blink for 10 s."""
    hub = _hub(hass, msg.get("entry_id"))
    await _run(
        connection,
        msg,
        hub.client.async_request(
            "POST", f"/nodes/{msg['node_id']}/identify", params={"seconds": "10"}
        ),
    )


@websocket_api.websocket_command(
    {
        vol.Required("type"): "bleloc/node/update",
        vol.Optional("entry_id"): str,
        vol.Required("node_id"): str,
    }
)
@websocket_api.require_admin
@websocket_api.async_response
async def ws_node_update(hass: HomeAssistant, connection, msg: dict) -> None:
    """Install the newest firmware for the node's board over the air."""
    hub = _hub(hass, msg.get("entry_id"))
    await _run(
        connection,
        msg,
        hub.client.async_request("POST", f"/nodes/{msg['node_id']}/update"),
    )


@websocket_api.websocket_command(
    {
        vol.Required("type"): "bleloc/node/adopt",
        vol.Optional("entry_id"): str,
        vol.Required("host"): str,
        vol.Optional("port"): vol.Coerce(int),
        vol.Optional("name"): str,
        vol.Optional("admin"): str,
    }
)
@websocket_api.require_admin
@websocket_api.async_response
async def ws_node_adopt(hass: HomeAssistant, connection, msg: dict) -> None:
    """Adopt a node over its HTTP API: key and server address go straight to it."""
    hub = _hub(hass, msg.get("entry_id"))
    body = {k: msg[k] for k in ("host", "port", "name", "admin") if msg.get(k)}
    await _run(connection, msg, hub.client.async_request("POST", "/discovered/adopt", body))


@websocket_api.websocket_command(
    {vol.Required("type"): "bleloc/discovered", vol.Optional("entry_id"): str}
)
@websocket_api.async_response
async def ws_discovered(hass: HomeAssistant, connection, msg: dict) -> None:
    """Nodes on the network that wait for their adoption."""
    hub = _hub(hass, msg.get("entry_id"))
    await _run(connection, msg, hub.client.async_request("GET", "/discovered"))


@websocket_api.websocket_command(
    {
        vol.Required("type"): "bleloc/setup/scan",
        vol.Optional("entry_id"): str,
        vol.Required("active"): bool,
    }
)
@websocket_api.require_admin
@websocket_api.async_response
async def ws_setup_scan(hass: HomeAssistant, connection, msg: dict) -> None:
    """Start or end the scan session: nodes report names and details for 3 min."""
    hub = _hub(hass, msg.get("entry_id"))
    method = "POST" if msg["active"] else "DELETE"
    await _run(connection, msg, hub.client.async_request(method, "/setup/scan"))


@websocket_api.websocket_command(
    {vol.Required("type"): "bleloc/setup/candidates", vol.Optional("entry_id"): str}
)
@websocket_api.require_admin
@websocket_api.async_response
async def ws_setup_candidates(hass: HomeAssistant, connection, msg: dict) -> None:
    """Untracked devices in range; polling keeps the scan session open."""
    hub = _hub(hass, msg.get("entry_id"))
    await _run(connection, msg, hub.client.async_request("GET", "/setup/candidates"))


@websocket_api.websocket_command(
    {
        vol.Required("type"): "bleloc/setup/start",
        vol.Optional("entry_id"): str,
        vol.Required("candidate_id"): str,
        vol.Optional("name"): str,
        vol.Optional("kind"): vol.In(["person", "item"]),
        vol.Optional("person"): str,
        vol.Optional("method"): vol.In(["add", "pair", "phone"]),
    }
)
@websocket_api.require_admin
@websocket_api.async_response
async def ws_setup_start(hass: HomeAssistant, connection, msg: dict) -> None:
    """Add the device, or let the nearest node pair with it to fetch its key."""
    hub = _hub(hass, msg.get("entry_id"))
    body = {
        k: msg[k] for k in ("candidate_id", "name", "kind", "person", "method") if msg.get(k)
    }
    await _run(connection, msg, hub.client.async_request("POST", "/setup", body))


@websocket_api.websocket_command(
    {
        vol.Required("type"): "bleloc/setup/status",
        vol.Optional("entry_id"): str,
        vol.Required("setup_id"): str,
    }
)
@websocket_api.require_admin
@websocket_api.async_response
async def ws_setup_status(hass: HomeAssistant, connection, msg: dict) -> None:
    """State of a running setup: waiting, done or failed."""
    hub = _hub(hass, msg.get("entry_id"))
    await _run(
        connection, msg, hub.client.async_request("GET", f"/setup/{msg['setup_id']}")
    )


@websocket_api.websocket_command(
    {
        vol.Required("type"): "bleloc/setup/cancel",
        vol.Optional("entry_id"): str,
        vol.Required("setup_id"): str,
    }
)
@websocket_api.require_admin
@websocket_api.async_response
async def ws_setup_cancel(hass: HomeAssistant, connection, msg: dict) -> None:
    """Stop waiting for the pairing."""
    hub = _hub(hass, msg.get("entry_id"))
    await _run(
        connection, msg, hub.client.async_request("DELETE", f"/setup/{msg['setup_id']}")
    )


@websocket_api.websocket_command(
    {vol.Required("type"): "bleloc/trackers", vol.Optional("entry_id"): str}
)
@websocket_api.async_response
async def ws_trackers(hass: HomeAssistant, connection, msg: dict) -> None:
    """Trackers in and near the house (AirTag, Find Hub, SmartTag, Tile)."""
    hub = _hub(hass, msg.get("entry_id"))
    await _run(connection, msg, hub.client.async_request("GET", "/trackers"))


@websocket_api.websocket_command(
    {
        vol.Required("type"): "bleloc/tracker/sound",
        vol.Optional("entry_id"): str,
        vol.Required("tracker_id"): str,
    }
)
@websocket_api.require_admin
@websocket_api.async_response
async def ws_tracker_sound(hass: HomeAssistant, connection, msg: dict) -> None:
    """Make a tracker away from its owner play a sound through the nearest node."""
    hub = _hub(hass, msg.get("entry_id"))
    await _run(
        connection,
        msg,
        hub.client.async_request("POST", f"/trackers/{quote(msg['tracker_id'], safe='')}/sound"),
    )


class BleLocPlanView(HomeAssistantView):
    """Plan image of a floor, fetched from the server with the entry's API key.

    The panel loads it through a signed path (auth/sign_path), since an SVG
    <image> cannot send the Authorization header.
    """

    url = "/api/bleloc/{entry_id}/plan/{floor_id}"
    name = "api:bleloc:plan"
    requires_auth = True

    async def get(self, request: web.Request, entry_id: str, floor_id: str) -> web.Response:
        """Return the image."""
        hass = request.app[KEY_HASS]
        try:
            hub = _hub(hass, entry_id)
            result = await hub.client.async_get_bytes(f"/plans/{floor_id}")
        except BleLocError as err:
            _LOGGER.debug("Plan image of %s failed: %s", floor_id, err)
            return web.Response(status=502)
        if result is None:
            return web.Response(status=404)
        body, content_type = result
        return web.Response(
            body=body,
            content_type=content_type,
            headers={"Cache-Control": "private, max-age=86400"},
        )
