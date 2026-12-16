"""Config flow for BLE-Loc: manual, Zeroconf, Supervisor discovery and reauth."""

from __future__ import annotations

from collections.abc import Mapping
import logging
from typing import Any

import voluptuous as vol

from homeassistant.config_entries import ConfigFlow, ConfigFlowResult
from homeassistant.const import CONF_API_KEY, CONF_HOST, CONF_PORT
from homeassistant.helpers.aiohttp_client import async_get_clientsession
from homeassistant.helpers.service_info.hassio import HassioServiceInfo
from homeassistant.helpers.service_info.zeroconf import ZeroconfServiceInfo

from .api import BleLocAuthError, BleLocClient, BleLocConnectionError
from .const import DEFAULT_NAME, DEFAULT_PORT, DOMAIN

_LOGGER = logging.getLogger(__name__)


class BleLocConfigFlow(ConfigFlow, domain=DOMAIN):
    """Handle a config flow for BLE-Loc."""

    VERSION = 1

    def __init__(self) -> None:
        self._host: str | None = None
        self._port: int = DEFAULT_PORT
        self._api_key: str | None = None
        self._name: str = DEFAULT_NAME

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
        """Server found via _bleloc._tcp.local."""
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
        await self.async_set_unique_id(str(server_id))
        self._abort_if_unique_id_configured(
            updates={
                CONF_HOST: self._host,
                CONF_PORT: self._port,
                CONF_API_KEY: self._api_key,
            }
        )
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
