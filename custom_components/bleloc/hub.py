"""Push hub: keeps the server state and the live WebSocket connection."""

from __future__ import annotations

import asyncio
import json
import logging
from collections.abc import Callable
from typing import Any

import aiohttp
from homeassistant.config_entries import ConfigEntry
from homeassistant.core import HomeAssistant, callback
from homeassistant.helpers import area_registry as ar
from homeassistant.helpers import device_registry as dr
from homeassistant.helpers import floor_registry as fr
from homeassistant.helpers.debounce import Debouncer
from homeassistant.helpers.dispatcher import async_dispatcher_send

from .api import BleLocAuthError, BleLocClient, BleLocConnectionError, BleLocError
from .const import (
    DOMAIN,
    EVENT_UNKNOWN_TRACKER,
    KIND_DEVICE,
    KIND_NODE,
    KIND_ROOM,
    KINDS,
    RECONNECT_MAX,
    RECONNECT_MIN,
    TRACKER_POLL_SECONDS,
    signal_connection,
    signal_new,
    signal_removed,
    signal_trackers,
    signal_update,
)
from .devinfo import node_device_fields

_LOGGER = logging.getLogger(__name__)


@callback
def _area_changed(event_data: Any) -> bool:
    """Device registry events that may change the area of a node's device."""
    action = event_data.get("action")
    if action == "create":
        return True
    return action == "update" and "area_id" in (event_data.get("changes") or {})


_SNAPSHOT_KEYS = {KIND_DEVICE: "devices", KIND_ROOM: "rooms", KIND_NODE: "nodes"}


class BleLocHub:
    """State of one BLE-Loc server, fed by snapshot and live events."""

    def __init__(
        self, hass: HomeAssistant, entry: ConfigEntry, client: BleLocClient
    ) -> None:
        self.hass = hass
        self.entry = entry
        self.client = client
        self.info: dict[str, Any] = {}
        self.floors: dict[str, dict[str, Any]] = {}
        # Digital Twin coupling, set up in async_setup_entry (twin.TwinSync).
        self.twin: Any = None
        self.objects: dict[str, dict[str, dict[str, Any]]] = {k: {} for k in KINDS}
        self.connected = False
        self.server_device_id: str | None = None
        self._task: asyncio.Task[None] | None = None
        self._ws: aiohttp.ClientWebSocketResponse | None = None
        self._backoff = RECONNECT_MIN
        self._area_assigned: set[str] = set()
        self._listeners: list[Callable[[dict[str, Any]], None]] = []
        self.trackers: list[dict[str, Any]] = []
        self._alerted: set[str] = set()
        self._tracker_task: asyncio.Task[None] | None = None
        self._unsub_registry: list[Callable[[], None]] = []
        self._registry_debouncer = Debouncer(
            hass, _LOGGER, cooldown=2.0, immediate=False, function=self.async_push_registry
        )

    # ------------------------------------------------------------------ access

    @property
    def server_id(self) -> str:
        """Server id from Info."""
        return str(self.info.get("id") or self.entry.unique_id or self.entry.entry_id)

    def get(self, kind: str, object_id: str) -> dict[str, Any] | None:
        """Return the current object or None if it no longer exists."""
        return self.objects[kind].get(object_id)

    def room_name(self, room_id: str | None) -> str | None:
        """Return the name of a room id."""
        if room_id is None:
            return None
        room = self.objects[KIND_ROOM].get(room_id)
        return room.get("name") if room else None

    # --------------------------------------------------------------- lifecycle

    async def async_setup(self) -> None:
        """Load the initial snapshot. Raises BleLocAuthError/BleLocConnectionError."""
        snapshot = await self.client.async_get_state()
        self._apply_snapshot(snapshot, notify=False)
        # The REST snapshot is current; the WebSocket keeps it current from here.
        self.connected = True
        await self.async_push_registry()

    def _registry_payload(self) -> dict[str, Any]:
        """Floors and areas of Home Assistant, for the selects in the BLE-Loc web UI."""
        floors = [
            {"floor_id": f.floor_id, "name": f.name, "level": f.level, "icon": f.icon}
            for f in fr.async_get(self.hass).async_list_floors()
        ]
        areas = [
            {"area_id": a.id, "name": a.name, "floor_id": a.floor_id, "icon": a.icon}
            for a in ar.async_get(self.hass).async_list_areas()
        ]
        return {"floors": floors, "areas": areas, "node_areas": self._node_areas()}

    def _node_areas(self) -> dict[str, str]:
        """Area of each node's device: the BLE-Loc device, else a device with its MAC (ESPHome).

        The server uses it as a hint where a node hangs that is not on the plan yet.
        """
        dev_reg = dr.async_get(self.hass)
        by_mac: dict[str, str] = {}
        for device in dev_reg.devices.values():
            if device.area_id is None:
                continue
            for conn_type, value in device.connections:
                if conn_type == dr.CONNECTION_NETWORK_MAC:
                    by_mac.setdefault(dr.format_mac(value), device.area_id)
        areas: dict[str, str] = {}
        for node_id in self.objects[KIND_NODE]:
            own = dev_reg.async_get_device_by_identifier(
                (DOMAIN, f"{self.server_id}_{KIND_NODE}_{node_id}"),
                self.entry.entry_id,
            )
            area_id = own.area_id if own is not None else None
            if area_id is None:
                area_id = by_mac.get(dr.format_mac(node_id))
            if area_id is not None:
                areas[node_id] = area_id
        return areas

    async def async_push_registry(self) -> None:
        """Send the floor and area registry to the server; older servers ignore it."""
        try:
            await self.client.async_request("PUT", "/ha/registry", self._registry_payload())
        except (BleLocError, BleLocConnectionError, aiohttp.ClientError, TimeoutError) as err:
            _LOGGER.debug("Sending floors and areas to BLE-Loc failed: %s", err)

    @callback
    def _registry_changed(self, _event: Any) -> None:
        self._registry_debouncer.async_schedule_call()

    @callback
    def async_start(self) -> None:
        """Start the WebSocket loop as a background task of the entry."""
        self._unsub_registry = [
            self.hass.bus.async_listen(ar.EVENT_AREA_REGISTRY_UPDATED, self._registry_changed),
            self.hass.bus.async_listen(fr.EVENT_FLOOR_REGISTRY_UPDATED, self._registry_changed),
            self.hass.bus.async_listen(
                dr.EVENT_DEVICE_REGISTRY_UPDATED,
                self._registry_changed,
                event_filter=_area_changed,
            ),
        ]
        self._task = self.entry.async_create_background_task(
            self.hass, self._run(), name=f"bleloc websocket {self.entry.title}"
        )
        self._tracker_task = self.entry.async_create_background_task(
            self.hass, self._poll_trackers(), name=f"bleloc trackers {self.entry.title}"
        )

    async def async_stop(self) -> None:
        """Stop the WebSocket loop."""
        for unsub in self._unsub_registry:
            unsub()
        self._unsub_registry = []
        self._registry_debouncer.async_shutdown()
        if self._ws is not None and not self._ws.closed:
            await self._ws.close()
        if self._tracker_task is not None:
            self._tracker_task.cancel()
            try:
                await self._tracker_task
            except asyncio.CancelledError:
                pass
            self._tracker_task = None
        if self._task is not None:
            self._task.cancel()
            try:
                await self._task
            except asyncio.CancelledError:
                pass
            self._task = None

    async def _poll_trackers(self) -> None:
        """Fetch the tracker list; fire an event when a foreign tracker starts to alert."""
        while True:
            if self.connected:
                try:
                    trackers = await self.client.async_request("GET", "/trackers")
                except BleLocError as err:
                    # Servers before 0.4.0 have no tracker list.
                    _LOGGER.debug("Tracker list unavailable: %s", err)
                else:
                    if isinstance(trackers, list):
                        self.async_set_trackers(trackers)
            await asyncio.sleep(TRACKER_POLL_SECONDS)

    @callback
    def async_set_trackers(self, trackers: list[dict[str, Any]]) -> None:
        """Store the list, fire bleloc_unknown_tracker once per alert, notify entities."""
        self.trackers = trackers
        alerting = {str(t.get("id")): t for t in trackers if t.get("alert")}
        for tracker_id, tracker in alerting.items():
            if tracker_id in self._alerted:
                continue
            self.hass.bus.async_fire(
                EVENT_UNKNOWN_TRACKER,
                {
                    "entry_id": self.entry.entry_id,
                    "tracker_id": tracker_id,
                    "network": tracker.get("network"),
                    "type": tracker.get("type"),
                    "room": tracker.get("room_name"),
                    "floor": tracker.get("floor_name"),
                    "present_since": tracker.get("present_since"),
                },
            )
        self._alerted = set(alerting)
        async_dispatcher_send(self.hass, signal_trackers(self.entry.entry_id))

    async def _run(self) -> None:
        while True:
            try:
                await self._listen()
            except BleLocAuthError:
                _LOGGER.warning("BLE-Loc server rejected the API key, starting reauth")
                self._set_connected(False)
                self.entry.async_start_reauth(self.hass)
                return
            except (BleLocConnectionError, aiohttp.ClientError, TimeoutError) as err:
                _LOGGER.debug("BLE-Loc connection lost: %s", err)
            except asyncio.CancelledError:
                raise
            except Exception:
                _LOGGER.exception("Unexpected error in BLE-Loc connection")
            self._set_connected(False)
            delay = self._backoff
            self._backoff = min(self._backoff * 2, RECONNECT_MAX)
            _LOGGER.debug("Reconnecting to BLE-Loc in %.0f s", delay)
            await asyncio.sleep(delay)

    async def _listen(self) -> None:
        self._ws = ws = await self.client.async_ws_connect()
        if not self.connected:
            # Reconnected: the server may have restarted or been reinstalled.
            self.hass.async_create_task(self.async_push_registry())
        try:
            async for msg in ws:
                if msg.type == aiohttp.WSMsgType.TEXT:
                    try:
                        data = json.loads(msg.data)
                    except ValueError:
                        _LOGGER.debug("Ignoring invalid message: %s", msg.data)
                        continue
                    await self._handle(data)
                elif msg.type in (
                    aiohttp.WSMsgType.ERROR,
                    aiohttp.WSMsgType.CLOSE,
                    aiohttp.WSMsgType.CLOSED,
                    aiohttp.WSMsgType.CLOSING,
                ):
                    break
        finally:
            if not ws.closed:
                await ws.close()
            self._ws = None
        raise BleLocConnectionError("WebSocket closed")

    @callback
    def async_assign_room_areas(self) -> None:
        """Put each room device into the Home Assistant area named by ha_area_id.

        Only devices without an area are changed, so a manual assignment wins.
        Runs after the entities exist, which keeps entity ids free of the area name.
        """
        dev_reg = dr.async_get(self.hass)
        area_reg = ar.async_get(self.hass)
        for room_id, room in self.objects[KIND_ROOM].items():
            area_id = room.get("ha_area_id")
            if not area_id or area_reg.async_get_area(area_id) is None:
                continue
            device = dev_reg.async_get_device_by_identifier(
                (DOMAIN, f"{self.server_id}_{KIND_ROOM}_{room_id}"),
                self.entry.entry_id,
            )
            if device is None or device.area_id is not None:
                continue
            if room_id in self._area_assigned:
                continue
            self._area_assigned.add(room_id)
            dev_reg.async_update_device(device.id, area_id=area_id)

    # ---------------------------------------------------------------- messages

    @callback
    def async_add_listener(
        self, listener: Callable[[dict[str, Any]], None]
    ) -> Callable[[], None]:
        """Receive every live message of the server (used by the Digital Twin stream)."""
        self._listeners.append(listener)

        @callback
        def remove() -> None:
            if listener in self._listeners:
                self._listeners.remove(listener)

        return remove

    async def _handle(self, message: dict[str, Any]) -> None:
        await self._handle_message(message)
        for listener in list(self._listeners):
            listener(message)

    async def _handle_message(self, message: dict[str, Any]) -> None:
        msg_type = message.get("type")
        data = message.get("data")
        if msg_type == "snapshot" and isinstance(data, dict):
            self._apply_snapshot(data, notify=True)
            self._backoff = RECONNECT_MIN
            self._set_connected(True)
            self.async_assign_room_areas()
        elif msg_type in KINDS and isinstance(data, dict) and "id" in data:
            self._apply_object(msg_type, data)
        elif msg_type == "removed" and isinstance(data, dict):
            kind, object_id = data.get("kind"), data.get("id")
            if kind in KINDS and object_id is not None:
                if self.objects[kind].pop(str(object_id), None) is not None:
                    async_dispatcher_send(
                        self.hass,
                        signal_update(self.entry.entry_id, kind, str(object_id)),
                    )
                self.async_remove_devices(kind, [str(object_id)])
        elif msg_type == "config_changed":
            try:
                snapshot = await self.client.async_get_state()
            except BleLocError as err:
                _LOGGER.debug("Reloading snapshot failed: %s", err)
                return
            self._apply_snapshot(snapshot, notify=True)
            self.async_assign_room_areas()
        else:
            _LOGGER.debug("Ignoring message type %s", msg_type)

    @callback
    def _apply_object(self, kind: str, data: dict[str, Any]) -> None:
        object_id = str(data["id"])
        is_new = object_id not in self.objects[kind]
        self.objects[kind][object_id] = data
        if kind == KIND_NODE and data.get("online"):
            self._abort_node_flows(object_id)
        if kind == KIND_NODE and not is_new:
            self._sync_node_device(object_id, data)
        entry_id = self.entry.entry_id
        if is_new:
            async_dispatcher_send(self.hass, signal_new(entry_id, kind), [object_id])
            if kind == KIND_NODE:
                self._registry_debouncer.async_schedule_call()
        async_dispatcher_send(self.hass, signal_update(entry_id, kind, object_id))
        # Device room names depend on rooms; refresh devices when a room is renamed.
        if kind == KIND_ROOM:
            self.async_assign_room_areas()
        if kind == KIND_ROOM and not is_new:
            for device_id, device in self.objects[KIND_DEVICE].items():
                if device.get("room_id") == object_id:
                    async_dispatcher_send(
                        self.hass, signal_update(entry_id, KIND_DEVICE, device_id)
                    )

    @callback
    def _sync_node_device(self, node_id: str, data: dict[str, Any]) -> None:
        """Keep name, model and firmware of an existing node device current.

        Home Assistant takes device info only when an entity is added, so a node
        that was renamed or moved from the BLE-Loc firmware to ESPHome kept its
        old device data until the next restart.
        """
        dev_reg = dr.async_get(self.hass)
        device = dev_reg.async_get_device_by_identifier(
            (DOMAIN, f"{self.server_id}_{KIND_NODE}_{node_id}"), self.entry.entry_id
        )
        if device is None:
            return
        fields = node_device_fields(node_id, data)
        changes: dict[str, Any] = {}
        name = data.get("name") or node_id
        if device.name != name:
            changes["name"] = name
        for key in ("model", "sw_version", "serial_number"):
            if getattr(device, key) != fields[key]:
                changes[key] = fields[key]
        connections = fields.get("connections")
        if connections and not connections <= device.connections:
            changes["merge_connections"] = connections
        if changes:
            dev_reg.async_update_device(device.id, **changes)

    @callback
    def _abort_node_flows(self, node_id: str) -> None:
        """Close setup cards of a node that is connected to this server.

        The node briefly announces adopted=0 over mDNS while it joins Wi-Fi;
        Home Assistant may turn that into a card after the setup finished.
        """
        flows = self.hass.config_entries.flow.async_progress_by_handler(
            DOMAIN, match_context={"unique_id": f"node_{node_id}"}
        )
        for flow in flows:
            self.hass.config_entries.flow.async_abort(flow["flow_id"])

    @callback
    def _apply_snapshot(self, snapshot: dict[str, Any], *, notify: bool) -> None:
        if isinstance(snapshot.get("server"), dict):
            self.info = snapshot["server"]
        self.floors = {
            str(f["id"]): f for f in snapshot.get("floors") or [] if "id" in f
        }
        entry_id = self.entry.entry_id
        for kind, key in _SNAPSHOT_KEYS.items():
            new_objects = {
                str(o["id"]): o for o in snapshot.get(key) or [] if "id" in o
            }
            old_ids = set(self.objects[kind])
            self.objects[kind] = new_objects
            if kind == KIND_NODE:
                for oid, node in new_objects.items():
                    if node.get("online"):
                        self._abort_node_flows(oid)
                    self._sync_node_device(oid, node)
            if not notify:
                continue
            added = [oid for oid in new_objects if oid not in old_ids]
            if added:
                async_dispatcher_send(self.hass, signal_new(entry_id, kind), added)
            for oid in old_ids | set(new_objects):
                async_dispatcher_send(self.hass, signal_update(entry_id, kind, oid))
            # An empty list may be a server fault; deletions also arrive as "removed".
            gone = [oid for oid in old_ids if oid not in new_objects]
            if gone and new_objects:
                self.async_remove_devices(kind, gone)

    def object_of(self, identifier: str) -> tuple[str, str] | None:
        """Kind and id of the object behind a device identifier of this server."""
        for kind in KINDS:
            prefix = f"{self.server_id}_{kind}_"
            if identifier.startswith(prefix):
                return kind, identifier[len(prefix) :]
        return None

    @callback
    def async_remove_devices(self, kind: str, object_ids: list[str]) -> None:
        """Remove the Home Assistant devices, and with them the entities, of deleted objects."""
        dev_reg = dr.async_get(self.hass)
        entry_id = self.entry.entry_id
        for object_id in object_ids:
            device = dev_reg.async_get_device_by_identifier(
                (DOMAIN, f"{self.server_id}_{kind}_{object_id}"), entry_id
            )
            if device is not None:
                dev_reg.async_update_device(device.id, remove_config_entry_id=entry_id)
        async_dispatcher_send(self.hass, signal_removed(entry_id, kind), object_ids)

    @callback
    def async_remove_stale_devices(self) -> None:
        """Remove devices of objects the server no longer knows, for example from before an update."""
        dev_reg = dr.async_get(self.hass)
        stale: dict[str, list[str]] = {}
        for device in dr.async_entries_for_config_entry(dev_reg, self.entry.entry_id):
            for domain, identifier in device.identifiers:
                found = self.object_of(identifier) if domain == DOMAIN else None
                if found is None:
                    continue
                kind, object_id = found
                # Skip a kind the server lists nothing for: that may be a fault, not a deletion.
                if self.objects[kind] and object_id not in self.objects[kind]:
                    stale.setdefault(kind, []).append(object_id)
        for kind, object_ids in stale.items():
            _LOGGER.debug("Removing %d stale %s devices", len(object_ids), kind)
            self.async_remove_devices(kind, object_ids)

    @callback
    def _set_connected(self, connected: bool) -> None:
        if self.connected == connected:
            return
        self.connected = connected
        async_dispatcher_send(self.hass, signal_connection(self.entry.entry_id))
