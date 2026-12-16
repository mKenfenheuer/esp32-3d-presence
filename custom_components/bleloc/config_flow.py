"""Config flow for BLE-Loc.

Servers: manual, Zeroconf, Supervisor discovery and reauth.
Nodes: unadopted nodes found via Zeroconf (already on Wi-Fi) or Bluetooth (no
Wi-Fi yet) are adopted into a configured server.
"""

from __future__ import annotations

import asyncio
from collections.abc import Mapping
from dataclasses import dataclass, field
from ipaddress import ip_address
import logging
import re
from typing import Any

from bleak.exc import BleakError
from improv_ble_client import Error as ImprovErrorCode, ImprovBLEClient
from improv_ble_client import errors as improv_errors
import voluptuous as vol
from yarl import URL

from homeassistant.components import bluetooth
from homeassistant.components.network import async_get_source_ip
from homeassistant.config_entries import (
    SOURCE_HASSIO,
    ConfigEntry,
    ConfigFlow,
    ConfigFlowResult,
)
from homeassistant.const import CONF_API_KEY, CONF_HOST, CONF_NAME, CONF_PORT
from homeassistant.core import callback
from homeassistant.data_entry_flow import AbortFlow
from homeassistant.exceptions import HomeAssistantError
from homeassistant.helpers.aiohttp_client import async_get_clientsession
from homeassistant.helpers.selector import (
    SelectOptionDict,
    SelectSelector,
    SelectSelectorConfig,
    SelectSelectorMode,
    TextSelector,
    TextSelectorConfig,
    TextSelectorType,
)
from homeassistant.helpers.service_info.hassio import HassioServiceInfo
from homeassistant.helpers.service_info.zeroconf import ZeroconfServiceInfo

from .api import (
    BleLocAuthError,
    BleLocClient,
    BleLocConnectionError,
    BleLocNodeConnectedError,
    NodeAlreadyAdoptedError,
    NodeError,
    NodeUnreachableError,
    async_send_node_adoption,
)
from .const import (
    BLE_MANUFACTURER_ID,
    CONF_NODE_ADMIN_PASSWORD,
    CONF_WIFI_PASSWORD,
    CONF_WIFI_SSID,
    DEFAULT_NAME,
    DEFAULT_PORT,
    DOMAIN,
    KIND_NODE,
    NODE_HTTP_PORT,
    NODE_NAME_MAX,
    NODE_PASSWORD_MAX,
    NODE_PASSWORD_MIN,
    NODE_SERVICE_TYPE,
    NODE_UDP_PORT,
)

_LOGGER = logging.getLogger(__name__)

CONF_SERVER = "server"
CONF_ADMIN_PASSWORD = "admin_password"

# After Wi-Fi setup over Bluetooth the node may need a moment for its web server.
NODE_HTTP_ATTEMPTS_AFTER_WIFI = 5
NODE_HTTP_RETRY_DELAY = 2.0

_NODE_ID = re.compile(r"[0-9a-f]{12}")


@dataclass(slots=True)
class _Node:
    """An unadopted node, found via mDNS (host known) or Bluetooth (no Wi-Fi yet)."""

    id: str
    host: str | None = None
    port: int = NODE_HTTP_PORT
    name: str = ""
    board: str = ""
    firmware: str = ""
    ble_address: str | None = None

    @property
    def short_id(self) -> str:
        return self.id[-6:].upper()

    @property
    def details(self) -> str:
        """Language-neutral summary for form descriptions."""
        if self.ble_address is not None:
            return "Bluetooth"
        return " · ".join(p for p in (self.host, self.board, self.firmware) if p)


@dataclass(slots=True)
class _WifiInput:
    """Validated input of the node_wifi form."""

    ssid: str
    password: str
    name: str
    admin_password: str
    form: dict[str, Any] = field(default_factory=dict)


@dataclass(slots=True)
class _Outcome:
    """Result of the provisioning task."""

    errors: dict[str, str] = field(default_factory=dict)
    error_text: str = ""
    abort: str | None = None


def _is_loopback(host: str) -> bool:
    name = host.strip().rstrip(".").lower()
    if name == "localhost" or name.endswith(".localhost"):
        return True
    try:
        return ip_address(name.strip("[]")).is_loopback
    except ValueError:
        return False


def _password_selector() -> TextSelector:
    return TextSelector(TextSelectorConfig(type=TextSelectorType.PASSWORD))


class BleLocConfigFlow(ConfigFlow, domain=DOMAIN):
    """Handle a config flow for BLE-Loc."""

    VERSION = 1

    def __init__(self) -> None:
        self._host: str | None = None
        self._port: int = DEFAULT_PORT
        self._api_key: str | None = None
        self._name: str = DEFAULT_NAME
        self._node: _Node | None = None
        self._server_entry_id: str | None = None
        self._wifi: _WifiInput | None = None
        self._provision_task: asyncio.Task[_Outcome] | None = None
        self._outcome: _Outcome | None = None

    async def _async_validate(
        self, host: str, port: int, api_key: str
    ) -> tuple[dict[str, Any] | None, dict[str, str]]:
        """Return (info, errors) for the given connection data."""
        client = BleLocClient(async_get_clientsession(self.hass), host, port, api_key)
        try:
            info = await client.async_get_info()
        except BleLocAuthError:
            return None, {"base": "invalid_auth"}
        except BleLocConnectionError:
            return None, {"base": "cannot_connect"}
        except Exception:
            _LOGGER.exception("Unexpected error while validating BLE-Loc")
            return None, {"base": "unknown"}
        if not isinstance(info, dict) or not info.get("id"):
            return None, {"base": "cannot_connect"}
        return info, {}

    def _create(
        self, info: dict[str, Any], host: str, port: int, api_key: str
    ) -> ConfigFlowResult:
        return self.async_create_entry(
            title=str(info.get("name") or DEFAULT_NAME),
            data={CONF_HOST: host, CONF_PORT: port, CONF_API_KEY: api_key},
        )

    # ------------------------------------------------------------------ manual

    async def async_step_user(
        self, user_input: dict[str, Any] | None = None
    ) -> ConfigFlowResult:
        """Manual setup with host, port and API key."""
        errors: dict[str, str] = {}
        if user_input is not None:
            host = user_input[CONF_HOST].strip()
            port = int(user_input[CONF_PORT])
            api_key = user_input[CONF_API_KEY].strip()
            info, errors = await self._async_validate(host, port, api_key)
            if info is not None:
                await self.async_set_unique_id(str(info["id"]))
                self._abort_if_unique_id_configured(
                    updates={CONF_HOST: host, CONF_PORT: port, CONF_API_KEY: api_key}
                )
                return self._create(info, host, port, api_key)

        defaults = user_input or {}
        return self.async_show_form(
            step_id="user",
            data_schema=vol.Schema(
                {
                    vol.Required(CONF_HOST, default=defaults.get(CONF_HOST, "")): str,
                    vol.Required(
                        CONF_PORT, default=defaults.get(CONF_PORT, DEFAULT_PORT)
                    ): vol.All(vol.Coerce(int), vol.Range(min=1, max=65535)),
                    vol.Required(CONF_API_KEY): str,
                }
            ),
            errors=errors,
        )

    # ---------------------------------------------------------------- zeroconf

    async def async_step_zeroconf(
        self, discovery_info: ZeroconfServiceInfo
    ) -> ConfigFlowResult:
        """Server found via _bleloc._tcp.local. or node via _bleloc-node._tcp.local."""
        if discovery_info.type == NODE_SERVICE_TYPE:
            return await self._async_step_node_discovered(discovery_info)
        server_id = discovery_info.properties.get("id")
        if not server_id or discovery_info.port is None:
            return self.async_abort(reason="invalid_discovery")
        self._host = discovery_info.host
        self._port = discovery_info.port
        await self.async_set_unique_id(str(server_id))
        self._abort_if_unique_id_configured(
            updates={CONF_HOST: self._host, CONF_PORT: self._port}
        )
        self.context["title_placeholders"] = {"name": f"{self._host}:{self._port}"}
        return await self.async_step_zeroconf_confirm()

    async def async_step_zeroconf_confirm(
        self, user_input: dict[str, Any] | None = None
    ) -> ConfigFlowResult:
        """Ask for the API key of a discovered server."""
        assert self._host is not None
        errors: dict[str, str] = {}
        if user_input is not None:
            api_key = user_input[CONF_API_KEY].strip()
            info, errors = await self._async_validate(self._host, self._port, api_key)
            if info is not None:
                if str(info["id"]) != self.unique_id:
                    return self.async_abort(reason="wrong_server")
                return self._create(info, self._host, self._port, api_key)

        return self.async_show_form(
            step_id="zeroconf_confirm",
            data_schema=vol.Schema({vol.Required(CONF_API_KEY): str}),
            description_placeholders={"host": self._host, "port": str(self._port)},
            errors=errors,
        )

    # ------------------------------------------------------------------ hassio

    async def async_step_hassio(
        self, discovery_info: HassioServiceInfo
    ) -> ConfigFlowResult:
        """Server announced by the BLE-Loc app through the Supervisor."""
        config = discovery_info.config
        server_id = config.get("id")
        host = config.get(CONF_HOST)
        api_key = config.get(CONF_API_KEY)
        if not server_id or not host or not api_key:
            return self.async_abort(reason="invalid_discovery")
        self._host = str(host)
        self._port = int(config.get(CONF_PORT) or DEFAULT_PORT)
        self._api_key = str(api_key)
        self._name = discovery_info.name or DEFAULT_NAME
        # The app announces itself both via the Supervisor and via mDNS. The
        # Supervisor discovery carries the API key, so it replaces a pending
        # mDNS flow for the same server instead of giving way to it.
        await self.async_set_unique_id(str(server_id), raise_on_progress=False)
        self._abort_if_unique_id_configured(
            updates={
                CONF_HOST: self._host,
                CONF_PORT: self._port,
                CONF_API_KEY: self._api_key,
            }
        )
        for flow in self._async_in_progress(include_uninitialized=True):
            if (
                flow["flow_id"] == self.flow_id
                or flow["context"].get("unique_id") != self.unique_id
            ):
                continue
            if flow["context"].get("source") == SOURCE_HASSIO:
                return self.async_abort(reason="already_in_progress")
            self.hass.config_entries.flow.async_abort(flow["flow_id"])
        self.context["title_placeholders"] = {"name": self._name}
        return await self.async_step_hassio_confirm()

    async def async_step_hassio_confirm(
        self, user_input: dict[str, Any] | None = None
    ) -> ConfigFlowResult:
        """Confirm the setup of the app-provided server."""
        assert self._host is not None and self._api_key is not None
        errors: dict[str, str] = {}
        if user_input is not None:
            info, errors = await self._async_validate(
                self._host, self._port, self._api_key
            )
            if info is not None:
                return self._create(info, self._host, self._port, self._api_key)

        return self.async_show_form(
            step_id="hassio_confirm",
            description_placeholders={"addon": self._name},
            errors=errors,
        )

    # ------------------------------------------------------------------ reauth

    async def async_step_reauth(
        self, entry_data: Mapping[str, Any]
    ) -> ConfigFlowResult:
        """The server rejected the stored API key."""
        return await self.async_step_reauth_confirm()

    async def async_step_reauth_confirm(
        self, user_input: dict[str, Any] | None = None
    ) -> ConfigFlowResult:
        """Ask for a new API key."""
        entry = self._get_reauth_entry()
        errors: dict[str, str] = {}
        if user_input is not None:
            api_key = user_input[CONF_API_KEY].strip()
            info, errors = await self._async_validate(
                entry.data[CONF_HOST], entry.data[CONF_PORT], api_key
            )
            if info is not None:
                await self.async_set_unique_id(str(info["id"]))
                self._abort_if_unique_id_mismatch(reason="wrong_server")
                return self.async_update_reload_and_abort(
                    entry, data_updates={CONF_API_KEY: api_key}
                )

        return self.async_show_form(
            step_id="reauth_confirm",
            data_schema=vol.Schema({vol.Required(CONF_API_KEY): str}),
            description_placeholders={"host": entry.data[CONF_HOST]},
            errors=errors,
        )

    # ------------------------------------------------------------------- nodes

    def _server_entries(self) -> list[ConfigEntry]:
        """Loaded server entries; ignored node entries are never loaded."""
        return self.hass.config_entries.async_loaded_entries(DOMAIN)

    def _server_entry(self) -> ConfigEntry:
        """The chosen server entry; abort with no_server if it is gone."""
        entry_id = self._server_entry_id
        entry = self.hass.config_entries.async_get_entry(entry_id) if entry_id else None
        if entry is None or entry not in self._server_entries():
            raise AbortFlow("no_server")
        return entry

    async def _async_step_node_discovered(
        self, discovery_info: ZeroconfServiceInfo
    ) -> ConfigFlowResult:
        """Unadopted node on the network (_bleloc-node._tcp.local.)."""
        props = discovery_info.properties
        node_id = str(props.get("id") or "").lower().replace(":", "")
        if not _NODE_ID.fullmatch(node_id) or discovery_info.port is None:
            return self.async_abort(reason="invalid_discovery")
        if str(props.get("adopted") or "0") != "0" or self._node_online(node_id):
            # An online node is adopted even if a stale mDNS record says otherwise:
            # the node announces adopted=0 briefly after joining Wi-Fi.
            return self.async_abort(reason="already_adopted")
        return await self._async_start_node_flow(
            _Node(
                id=node_id,
                host=discovery_info.host,
                port=discovery_info.port,
                name=str(props.get("name") or "")[:NODE_NAME_MAX],
                board=str(props.get("board") or ""),
                firmware=str(props.get("fw") or ""),
            )
        )

    async def async_step_bluetooth(
        self, discovery_info: bluetooth.BluetoothServiceInfoBleak
    ) -> ConfigFlowResult:
        """Unprovisioned node without Wi-Fi, found via Bluetooth."""
        data = discovery_info.manufacturer_data.get(BLE_MANUFACTURER_ID)
        if data is None or len(data) < 6:
            return self.async_abort(reason="not_supported")
        return await self._async_start_node_flow(
            _Node(id=data[:6].hex(), ble_address=discovery_info.address)
        )

    async def _async_start_node_flow(self, node: _Node) -> ConfigFlowResult:
        # The same unique id for mDNS and Bluetooth: one flow per node, and the
        # user can ignore a node.
        await self.async_set_unique_id(f"node_{node.id}")
        self._abort_if_unique_id_configured()
        self._node = node
        self.context["title_placeholders"] = {"name": f"BLE-Loc node {node.short_id}"}
        # No server check here: an abort during discovery would hide the node
        # without telling the user why. node_confirm aborts when it is opened.
        return await self._async_node_next_step(self._server_entries())

    async def _async_node_next_step(
        self, servers: list[ConfigEntry]
    ) -> ConfigFlowResult:
        """Skip the server choice if there is exactly one server."""
        if len(servers) == 1:
            self._server_entry_id = servers[0].entry_id
            return await self._async_step_node_details()
        return self._async_show_node_confirm(servers)

    async def _async_step_node_details(self) -> ConfigFlowResult:
        assert self._node is not None
        if self._node.ble_address is not None:
            return await self.async_step_node_wifi()
        return await self.async_step_node_adopt()

    def _async_show_node_confirm(
        self, servers: list[ConfigEntry], errors: dict[str, str] | None = None
    ) -> ConfigFlowResult:
        assert self._node is not None
        schema: dict[Any, Any] = {}
        if len(servers) > 1:
            schema[vol.Required(CONF_SERVER, default=servers[0].entry_id)] = (
                SelectSelector(
                    SelectSelectorConfig(
                        options=[
                            SelectOptionDict(value=e.entry_id, label=e.title)
                            for e in servers
                        ],
                        mode=SelectSelectorMode.DROPDOWN,
                    )
                )
            )
        return self.async_show_form(
            step_id="node_confirm",
            data_schema=vol.Schema(schema),
            description_placeholders={
                "node_id": self._node.id.upper(),
                "details": self._node.details,
            },
            errors=errors,
        )

    async def async_step_node_confirm(
        self, user_input: dict[str, Any] | None = None
    ) -> ConfigFlowResult:
        """Pick the server if there are several."""
        assert self._node is not None
        servers = self._server_entries()
        if not servers:
            return self.async_abort(reason="no_server")
        if user_input is None:
            return await self._async_node_next_step(servers)
        if len(servers) == 1:
            self._server_entry_id = servers[0].entry_id
        else:
            chosen = user_input.get(CONF_SERVER)
            if chosen not in {e.entry_id for e in servers}:
                return self._async_show_node_confirm(servers, {"base": "no_server"})
            self._server_entry_id = chosen
        return await self._async_step_node_details()

    def _validate_node_input(
        self, user_input: dict[str, Any], stored_password: str | None
    ) -> tuple[str, str, dict[str, str]]:
        """Return (name, admin password, errors)."""
        name = str(user_input.get(CONF_NAME) or "").strip()
        password = stored_password or str(user_input.get(CONF_ADMIN_PASSWORD) or "")
        errors: dict[str, str] = {}
        if len(name) > NODE_NAME_MAX:
            errors[CONF_NAME] = "name_too_long"
        if not NODE_PASSWORD_MIN <= len(password) <= NODE_PASSWORD_MAX:
            errors[CONF_ADMIN_PASSWORD] = "invalid_password"
        return name, password, errors

    def _node_schema(
        self, entry: ConfigEntry, defaults: Mapping[str, Any]
    ) -> dict[Any, Any]:
        """Name and, unless stored, admin password fields."""
        assert self._node is not None
        schema: dict[Any, Any] = {
            vol.Optional(
                CONF_NAME,
                description={
                    "suggested_value": defaults.get(CONF_NAME, self._node.name)
                },
            ): TextSelector()
        }
        if not entry.data.get(CONF_NODE_ADMIN_PASSWORD):
            schema[vol.Required(CONF_ADMIN_PASSWORD)] = _password_selector()
        return schema

    def _store_server_data(self, entry: ConfigEntry, **updates: str) -> None:
        """Remember password and Wi-Fi settings for further nodes."""
        if not entry.data.get(CONF_NODE_ADMIN_PASSWORD):
            updates[CONF_NODE_ADMIN_PASSWORD] = updates.pop("admin_password")
        else:
            updates.pop("admin_password")
        data = {**entry.data, **updates}
        if data != dict(entry.data):
            self.hass.config_entries.async_update_entry(entry, data=data)

    async def async_step_node_adopt(
        self, user_input: dict[str, Any] | None = None
    ) -> ConfigFlowResult:
        """Node on the network: ask for name and admin password, then adopt it."""
        assert self._node is not None
        entry = self._server_entry()
        errors: dict[str, str] = {}
        error_text = ""

        if user_input is not None:
            name, password, errors = self._validate_node_input(
                user_input, entry.data.get(CONF_NODE_ADMIN_PASSWORD)
            )
            if not errors:
                failure = await self._async_adopt(entry, name, password)
                if failure is None:
                    self._store_server_data(entry, admin_password=password)
                    return self._async_abort_adopted(entry)
                errors, error_text = failure

        return self.async_show_form(
            step_id="node_adopt",
            data_schema=vol.Schema(self._node_schema(entry, user_input or {})),
            description_placeholders={
                "node_id": self._node.id.upper(),
                "details": self._node.details,
                "server": entry.title,
                "error": error_text,
            },
            errors=errors,
        )

    async def async_step_node_wifi(
        self, user_input: dict[str, Any] | None = None
    ) -> ConfigFlowResult:
        """Node via Bluetooth: ask for Wi-Fi, name and admin password."""
        assert self._node is not None
        entry = self._server_entry()
        if user_input is None:
            return self._async_show_node_wifi(entry)

        name, password, errors = self._validate_node_input(
            user_input, entry.data.get(CONF_NODE_ADMIN_PASSWORD)
        )
        ssid = str(user_input.get(CONF_WIFI_SSID) or "")
        wifi_password = str(user_input.get(CONF_WIFI_PASSWORD) or "")
        if not ssid.strip() or len(ssid.encode()) > 32:
            errors[CONF_WIFI_SSID] = "invalid_ssid"
        if wifi_password and not 8 <= len(wifi_password) <= 63:
            errors[CONF_WIFI_PASSWORD] = "invalid_wifi_password"
        if errors:
            return self._async_show_node_wifi(entry, errors, form=user_input)
        self._wifi = _WifiInput(ssid, wifi_password, name, password, dict(user_input))
        return await self.async_step_node_provision()

    def _async_show_node_wifi(
        self,
        entry: ConfigEntry,
        errors: dict[str, str] | None = None,
        error_text: str = "",
        form: Mapping[str, Any] | None = None,
    ) -> ConfigFlowResult:
        assert self._node is not None
        form = form or {}
        schema: dict[Any, Any] = {
            vol.Required(
                CONF_WIFI_SSID,
                description={
                    "suggested_value": form.get(
                        CONF_WIFI_SSID, entry.data.get(CONF_WIFI_SSID)
                    )
                },
            ): TextSelector(),
            vol.Optional(
                CONF_WIFI_PASSWORD,
                description={
                    "suggested_value": form.get(
                        CONF_WIFI_PASSWORD, entry.data.get(CONF_WIFI_PASSWORD)
                    )
                },
            ): _password_selector(),
            **self._node_schema(entry, form),
        }
        return self.async_show_form(
            step_id="node_wifi",
            data_schema=vol.Schema(schema),
            description_placeholders={
                "node_id": self._node.id.upper(),
                "server": entry.title,
                "error": error_text,
            },
            errors=errors,
        )

    async def async_step_node_provision(
        self, user_input: dict[str, Any] | None = None
    ) -> ConfigFlowResult:
        """Send Wi-Fi over Bluetooth and adopt the node, as a progress step."""
        if self._provision_task is None:
            self._provision_task = self.hass.async_create_task(
                self._async_provision(), eager_start=False
            )
        if not self._provision_task.done():
            return self.async_show_progress(
                step_id="node_provision",
                progress_action="provisioning",
                progress_task=self._provision_task,
            )
        try:
            self._outcome = self._provision_task.result()
        except Exception:
            _LOGGER.exception("Unexpected error while setting up the node")
            self._outcome = _Outcome(abort="unknown")
        self._provision_task = None
        return self.async_show_progress_done(next_step_id="node_provision_done")

    async def async_step_node_provision_done(
        self, user_input: dict[str, Any] | None = None
    ) -> ConfigFlowResult:
        """Show the result of the provisioning task."""
        assert self._outcome is not None and self._wifi is not None
        outcome, self._outcome = self._outcome, None
        if outcome.abort is not None:
            return self.async_abort(reason=outcome.abort)
        entry = self._server_entry()
        if outcome.errors:
            return self._async_show_node_wifi(
                entry, outcome.errors, outcome.error_text, self._wifi.form
            )
        return self._async_abort_adopted(entry)

    async def _async_provision(self) -> _Outcome:
        """Wi-Fi over Bluetooth (unless done before), then the adoption."""
        node, wifi = self._node, self._wifi
        assert node is not None and node.ble_address is not None and wifi is not None
        try:
            entry = self._server_entry()
        except AbortFlow as err:
            return _Outcome(abort=err.reason)

        # A retry after a failed adoption must not send Wi-Fi again: the node
        # is on the network already.
        if node.host is None:
            ble_device = bluetooth.async_ble_device_from_address(
                self.hass, node.ble_address, connectable=True
            )
            if ble_device is None:
                return _Outcome({"base": "ble_error"}, "out of Bluetooth range")
            try:
                redirect_url = await ImprovBLEClient(ble_device).provision(
                    wifi.ssid, wifi.password, None
                )
            except improv_errors.ProvisioningFailed as err:
                if err.error == ImprovErrorCode.UNABLE_TO_CONNECT:
                    return _Outcome({"base": "wifi_unable_to_connect"})
                return _Outcome({"base": "ble_error"}, err.error.name)
            except (
                BleakError,
                improv_errors.ImprovError,
                improv_errors.CharacteristicMissingError,
            ) as err:
                _LOGGER.debug("Bluetooth setup of node %s failed: %s", node.id, err)
                return _Outcome({"base": "ble_error"}, str(err) or type(err).__name__)
            # The node reports "http://<ipv4>/"; it is the only source of its address.
            url = URL(redirect_url) if redirect_url else None
            host = url.host if url is not None and url.absolute else None
            if not host:
                return _Outcome({"base": "node_error"}, "no address reported")
            node.host = host
            node.port = url.port or NODE_HTTP_PORT
            _LOGGER.debug("Node %s joined Wi-Fi with address %s", node.id, host)

        try:
            failure = await self._async_adopt(
                entry, wifi.name, wifi.admin_password, NODE_HTTP_ATTEMPTS_AFTER_WIFI
            )
        except AbortFlow as err:
            return _Outcome(abort=err.reason)
        if failure is not None:
            return _Outcome(*failure)

        # Stored here, not in the done step: the node is adopted even if the
        # user closed the dialog meanwhile.
        self._store_server_data(
            entry,
            admin_password=wifi.admin_password,
            **{CONF_WIFI_SSID: wifi.ssid, CONF_WIFI_PASSWORD: wifi.password},
        )
        # A factory-reset node then shows up again.
        bluetooth.async_clear_address_from_match_history(self.hass, node.ble_address)
        return _Outcome()

    @callback
    def _node_online(self, node_id: str) -> bool:
        """True if a set-up server reports the node as connected."""
        for entry in self._server_entries():
            hub = getattr(entry, "runtime_data", None)
            node = hub.get(KIND_NODE, node_id) if hub is not None else None
            if node is not None and node.get("online"):
                return True
        return False

    @callback
    def _async_abort_adopted(self, entry: ConfigEntry) -> ConfigFlowResult:
        # Bluetooth and mDNS may both have offered the node: close the other card.
        for flow in self._async_in_progress(include_uninitialized=True):
            if (
                flow["flow_id"] != self.flow_id
                and flow["context"].get("unique_id") == self.unique_id
            ):
                self.hass.config_entries.flow.async_abort(flow["flow_id"])
        return self.async_abort(
            reason="node_adopted", description_placeholders={"server": entry.title}
        )

    async def _async_adopt(
        self, entry: ConfigEntry, name: str, password: str, attempts: int = 1
    ) -> tuple[dict[str, str], str] | None:
        """Register the node with the server and provision it over HTTP.

        Returns None on success or (errors, error text) for the form. Raises
        AbortFlow if the node is already adopted.
        """
        node = self._node
        assert node is not None and node.host is not None
        try:
            server_host = await self._async_server_host_for_node(entry)
        except HomeAssistantError as err:
            _LOGGER.warning("No source address towards %s: %s", node.host, err)
            return {"base": "node_error"}, str(err)

        session = async_get_clientsession(self.hass)
        client = BleLocClient(
            session,
            entry.data[CONF_HOST],
            entry.data[CONF_PORT],
            entry.data[CONF_API_KEY],
        )
        try:
            adopted = await client.async_adopt_node(node.id, name)
        except BleLocNodeConnectedError as err:
            raise AbortFlow("already_adopted") from err
        except BleLocAuthError:
            return {"base": "invalid_auth"}, ""
        except BleLocConnectionError as err:
            _LOGGER.debug("Adopt request to the server failed: %s", err)
            return {"base": "cannot_connect"}, ""

        data = {
            "key": str(adopted["key"]),
            "server_host": server_host,
            "server_port": str(int(adopted.get("udp_port") or NODE_UDP_PORT)),
            "admin": password,
        }
        if name:
            data["name"] = name
        for attempt in range(1, attempts + 1):
            try:
                await async_send_node_adoption(session, node.host, node.port, data)
            except NodeAlreadyAdoptedError as err:
                raise AbortFlow("already_adopted") from err
            except NodeUnreachableError as err:
                if attempt < attempts:
                    await asyncio.sleep(NODE_HTTP_RETRY_DELAY)
                    continue
                _LOGGER.debug("Node %s did not answer: %s", node.id, err)
                return {"base": "node_error"}, str(err)
            except NodeError as err:
                _LOGGER.debug("Node %s rejected the adoption: %s", node.id, err)
                return {"base": "node_error"}, str(err)
            return None
        return {"base": "node_error"}, ""

    async def _async_server_host_for_node(self, entry: ConfigEntry) -> str:
        """Server address the node should use.

        The app (Supervisor discovery) runs on the host network and the entry
        stores 127.0.0.1; use the address Home Assistant reaches the node from.
        """
        assert self._node is not None and self._node.host is not None
        host = str(entry.data[CONF_HOST])
        if entry.source != SOURCE_HASSIO and not _is_loopback(host):
            return host
        return await async_get_source_ip(self.hass, target_ip=self._node.host)
