"""HTTP and WebSocket client for the BLE-Loc server (docs/api.md)."""

from __future__ import annotations

import asyncio
from typing import Any

import aiohttp

from .const import API_PREFIX, REQUEST_TIMEOUT, WS_HEARTBEAT


class BleLocError(Exception):
    """Base error of the client."""


class BleLocConnectionError(BleLocError):
    """The server is unreachable or answered with an unexpected status."""


class BleLocAuthError(BleLocError):
    """The server rejected the API key (HTTP 401)."""


class BleLocClient:
    """Minimal client for the BLE-Loc REST and WebSocket API."""

    def __init__(
        self, session: aiohttp.ClientSession, host: str, port: int, api_key: str
    ) -> None:
        self._session = session
        self._host = host
        self._port = port
        self._api_key = api_key

    @property
    def base_url(self) -> str:
        """Base URL of the web UI, used as configuration URL."""
        host = f"[{self._host}]" if ":" in self._host else self._host
        return f"http://{host}:{self._port}"

    @property
    def _headers(self) -> dict[str, str]:
        return {"Authorization": f"Bearer {self._api_key}"}

    async def _get(self, path: str) -> Any:
        url = f"{self.base_url}{API_PREFIX}{path}"
        try:
            async with asyncio.timeout(REQUEST_TIMEOUT):
                async with self._session.get(url, headers=self._headers) as resp:
                    if resp.status in (401, 403):
                        raise BleLocAuthError(f"API key rejected ({resp.status})")
                    if resp.status != 200:
                        raise BleLocConnectionError(
                            f"Unexpected status {resp.status} for {path}"
                        )
                    return await resp.json()
        except (aiohttp.ClientError, TimeoutError, ValueError) as err:
            raise BleLocConnectionError(str(err) or type(err).__name__) from err

    async def async_get_info(self) -> dict[str, Any]:
        """Return the Info object."""
        return await self._get("/info")

    async def async_get_state(self) -> dict[str, Any]:
        """Return the Snapshot object."""
        return await self._get("/state")

    async def async_ws_connect(self) -> aiohttp.ClientWebSocketResponse:
        """Open the live event WebSocket."""
        url = f"{self.base_url}{API_PREFIX}/ws"
        try:
            return await self._session.ws_connect(
                url,
                headers=self._headers,
                heartbeat=WS_HEARTBEAT,
                timeout=aiohttp.ClientWSTimeout(ws_receive=None, ws_close=10.0),
            )
        except aiohttp.WSServerHandshakeError as err:
            if err.status in (401, 403):
                raise BleLocAuthError(f"API key rejected ({err.status})") from err
            raise BleLocConnectionError(str(err)) from err
        except (aiohttp.ClientError, TimeoutError) as err:
            raise BleLocConnectionError(str(err) or type(err).__name__) from err
