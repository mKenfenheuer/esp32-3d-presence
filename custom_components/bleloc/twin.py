"""Digital Twin coupling: floor plans from Digital Twin, positions back to it.

When the Digital Twin integration (domain ``digital_twin``) is loaded, its
layout becomes the source of truth for BLE-Loc's floors, rooms and walls: the
hub sends the relevant levels to the server (``PUT /twin``) at start and after
every save in Digital Twin. The server answers with the floor each storey
became and the origin of its metre grid, which turns BLE-Loc positions back
into Digital Twin centimetres.

Digital Twin shows the located devices live through the WebSocket command
``bleloc/twin/subscribe``; positions do not go through entity attributes, so
the recorder does not store two updates per second and device.
"""

from __future__ import annotations

import logging
from collections.abc import Callable
from typing import TYPE_CHECKING, Any

import voluptuous as vol
from homeassistant.components import websocket_api
from homeassistant.config_entries import ConfigEntryState
from homeassistant.core import CALLBACK_TYPE, HomeAssistant, callback
from homeassistant.helpers import entity_registry as er
from homeassistant.helpers.dispatcher import async_dispatcher_connect
from homeassistant.helpers.event import async_call_later

from .api import BleLocError
from .const import DOMAIN, KIND_DEVICE

if TYPE_CHECKING:
    from .hub import BleLocHub

_LOGGER = logging.getLogger(__name__)

TWIN_DOMAIN = "digital_twin"
TWIN_SIGNAL = f"{TWIN_DOMAIN}_updated"
# Level kinds BLE-Loc locates in. Gardens and roofs hold no rooms.
TWIN_LEVEL_KINDS = ("floor", "basement", "attic", "garage", "other")
# Elements the server needs for rooms, walls and the 2D drawing.
TWIN_ELEMENT_TYPES = ("wall", "room", "door", "window", "shape", "column", "label")
# At most two position messages per second.
STREAM_INTERVAL = 0.5


def twin_layout(hass: HomeAssistant) -> dict[str, Any] | None:
    """Current Digital Twin layout, or None if the integration is not loaded."""
    store = (hass.data.get(TWIN_DOMAIN) or {}).get("store")
    data = getattr(store, "data", None)
    return data if isinstance(data, dict) else None


def twin_payload(layout: dict[str, Any]) -> dict[str, Any]:
    """The part of the layout the server needs, in Digital Twin's units (cm)."""
    levels = []
    for level in layout.get("levels") or []:
        if level.get("kind", "floor") not in TWIN_LEVEL_KINDS:
            continue
        levels.append(
            {
                "id": level["id"],
                "name": level.get("name") or level["id"],
                "kind": level.get("kind", "floor"),
                "floor_id": level.get("floor_id"),
                "elevation": level.get("elevation") or 0,
                "height": level.get("height") or 260,
                "elements": [
                    el
                    for el in level.get("elements") or []
                    if el.get("type") in TWIN_ELEMENT_TYPES
                ],
            }
        )
    return {"revision": layout.get("revision", 0), "levels": levels}


class TwinSync:
    """Keeps the server's floors in step with Digital Twin and streams positions."""

    def __init__(self, hub: BleLocHub) -> None:
        self.hub = hub
        self.hass = hub.hass
        # BLE-Loc floor id -> (Digital Twin level id, origin x cm, origin y cm)
        self.floors: dict[str, tuple[str, float, float]] = {}
        self.active = False
        self._unsubs: list[CALLBACK_TYPE] = []
        self._streams: set[Callable[[dict[str, Any]], None]] = set()
        self._pending: CALLBACK_TYPE | None = None
        self._revision: int | None = None

    @callback
    def async_start(self) -> None:
        """Push the layout now and after every save in Digital Twin."""
        self._unsubs.append(
            async_dispatcher_connect(self.hass, TWIN_SIGNAL, self._on_twin_saved)
        )
        self._unsubs.append(self.hub.async_add_listener(self._on_live))
        self.hass.async_create_task(self.async_push(), eager_start=False)

    @callback
    def async_stop(self) -> None:
        for unsub in self._unsubs:
            unsub()
        self._unsubs.clear()
        if self._pending:
            self._pending()
            self._pending = None

    @callback
    def _on_twin_saved(self, revision: int) -> None:
        self.hass.async_create_task(self.async_push(), eager_start=False)

    async def async_push(self) -> None:
        """Send the layout to the server; without Digital Twin, read the server's state."""
        layout = twin_layout(self.hass)
        try:
            if layout is None:
                result = await self.hub.client.async_request("GET", "/twin")
            else:
                if layout.get("revision") == self._revision and self.active:
                    return
                result = await self.hub.client.async_request(
                    "PUT", "/twin", twin_payload(layout)
                )
                self._revision = layout.get("revision")
        except BleLocError as err:
            # Servers before 0.5.0 know no /twin; the old floors stay.
            _LOGGER.debug("Digital Twin sync failed: %s", err)
            return
        self._apply(result)

    @callback
    def _apply(self, result: Any) -> None:
        floors = (result or {}).get("floors") if isinstance(result, dict) else None
        self.active = bool(result and result.get("active"))
        origin = (result or {}).get("origin") or {}
        ox, oy = float(origin.get("x") or 0), float(origin.get("y") or 0)
        self.floors = {
            f["id"]: (f["level_id"], ox, oy)
            for f in floors or []
            if f.get("id") and f.get("level_id")
        }
        self._schedule()

    # ---------------------------------------------------------------- stream

    @callback
    def async_add_stream(self, send: Callable[[dict[str, Any]], None]) -> CALLBACK_TYPE:
        self._streams.add(send)
        send(self.positions())

        @callback
        def remove() -> None:
            self._streams.discard(send)

        return remove

    @callback
    def _on_live(self, message: dict[str, Any]) -> None:
        if message.get("type") in ("snapshot", KIND_DEVICE, "removed"):
            self._schedule()
        elif message.get("type") == "config_changed":
            self.hass.async_create_task(self.async_push(), eager_start=False)

    @callback
    def _schedule(self) -> None:
        if not self._streams or self._pending:
            return
        self._pending = async_call_later(self.hass, STREAM_INTERVAL, self._flush)

    @callback
    def _flush(self, _now: Any) -> None:
        self._pending = None
        message = self.positions()
        for send in list(self._streams):
            send(message)

    @callback
    def positions(self) -> dict[str, Any]:
        """Located devices in Digital Twin coordinates."""
        registry = er.async_get(self.hass)
        devices = []
        for data in self.hub.objects.get(KIND_DEVICE, {}).values():
            mapping = self.floors.get(data.get("floor_id") or "")
            x, y = data.get("x"), data.get("y")
            if not mapping or not data.get("home") or x is None or y is None:
                continue
            level_id, ox, oy = mapping
            unique_id = f"{self.hub.server_id}_{KIND_DEVICE}_{data['id']}_tracker"
            devices.append(
                {
                    "id": data["id"],
                    "name": data.get("name") or data["id"],
                    "icon": data.get("icon") or "mdi:cellphone",
                    "person": data.get("person"),
                    "kind": data.get("kind"),
                    "entity_id": registry.async_get_entity_id(
                        "device_tracker", DOMAIN, unique_id
                    ),
                    "level_id": level_id,
                    "x": round(ox + float(x) * 100, 1),
                    "y": round(oy + float(y) * 100, 1),
                    "accuracy": round(float(data.get("uncertainty") or 1.5) * 100),
                    "room": data.get("room_name"),
                    "stale": float(data.get("confidence") or 0) < 0.3,
                }
            )
        return {"devices": devices}


@callback
def async_setup_twin_api(hass: HomeAssistant) -> None:
    """Register the WebSocket command Digital Twin subscribes to."""
    websocket_api.async_register_command(hass, ws_twin_subscribe)


@websocket_api.websocket_command({vol.Required("type"): "bleloc/twin/subscribe"})
@callback
def ws_twin_subscribe(hass: HomeAssistant, connection, msg: dict) -> None:
    """Stream the located devices of every loaded BLE-Loc server as one list."""
    hubs = [
        e.runtime_data
        for e in hass.config_entries.async_entries(DOMAIN)
        if e.state is ConfigEntryState.LOADED and getattr(e.runtime_data, "twin", None)
    ]
    latest: dict[int, list[dict[str, Any]]] = {}

    def sender(index: int) -> Callable[[dict[str, Any]], None]:
        @callback
        def send(message: dict[str, Any]) -> None:
            latest[index] = message["devices"]
            devices = [d for part in latest.values() for d in part]
            connection.send_message(
                websocket_api.event_message(msg["id"], {"devices": devices})
            )

        return send

    removers: list[CALLBACK_TYPE] = []

    @callback
    def unsubscribe() -> None:
        for remove in removers:
            remove()

    connection.subscriptions[msg["id"]] = unsubscribe
    connection.send_result(msg["id"])
    # The first list follows the result, as subscribers expect.
    removers.extend(hub.twin.async_add_stream(sender(i)) for i, hub in enumerate(hubs))
    if not hubs:
        connection.send_message(websocket_api.event_message(msg["id"], {"devices": []}))
