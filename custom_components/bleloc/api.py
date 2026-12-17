"""HTTP and WebSocket client for the BLE-Loc server (docs/api.md)."""

from __future__ import annotations

import asyncio
from typing import Any

import aiohttp
from yarl import URL

from .const import API_PREFIX, REQUEST_TIMEOUT, WS_HEARTBEAT


class BleLocError(Exception):
    """Base error of the client."""


class BleLocConnectionError(BleLocError):
    """The server is unreachable or answered with an unexpected status."""


class BleLocAuthError(BleLocError):
    """The server rejected the API key (HTTP 401)."""


class BleLocNodeConnectedError(BleLocError):
    """The server refused to adopt a node that is connected to it (HTTP 409)."""


class NodeError(BleLocError):
    """The node is unreachable or rejected the adoption request."""


class NodeAlreadyAdoptedError(NodeError):
    """The node already has a key or an admin password (HTTP 403)."""


class NodeUnreachableError(NodeError):
    """The node did not answer; it may still be starting its web server."""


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

    async def _post(
        self,
        path: str,
        payload: dict[str, Any],
        conflict: type[BleLocError] | None = None,
    ) -> Any:
        url = f"{self.base_url}{API_PREFIX}{path}"
        try:
            async with asyncio.timeout(REQUEST_TIMEOUT):
                async with self._session.post(
                    url, headers=self._headers, json=payload
                ) as resp:
                    if resp.status in (401, 403):
                        raise BleLocAuthError(f"API key rejected ({resp.status})")
                    if resp.status == 409 and conflict is not None:
                        raise conflict(f"Conflict for {path}")
                    if resp.status != 200:
                        raise BleLocConnectionError(
                            f"Unexpected status {resp.status} for {path}"
                        )
                    return await resp.json()
        except (aiohttp.ClientError, TimeoutError, ValueError) as err:
            raise BleLocConnectionError(str(err) or type(err).__name__) from err

    async def async_request(
        self,
        method: str,
        path: str,
        payload: dict[str, Any] | None = None,
        params: dict[str, str] | None = None,
    ) -> Any:
        """Call the API and return the JSON body; errors carry the server's message."""
        url = f"{self.base_url}{API_PREFIX}{path}"
        try:
            async with asyncio.timeout(REQUEST_TIMEOUT * 2):
                async with self._session.request(
                    method, url, headers=self._headers, json=payload, params=params
                ) as resp:
                    if resp.status in (401, 403):
                        raise BleLocAuthError(f"API key rejected ({resp.status})")
                    try:
                        body = await resp.json(content_type=None)
                    except ValueError:
                        body = None
                    if resp.status >= 400:
                        message = (
                            str(body.get("error") or "") if isinstance(body, dict) else ""
                        )
                        raise BleLocError(message or f"HTTP {resp.status} for {path}")
                    return body
        except (aiohttp.ClientError, TimeoutError) as err:
            raise BleLocConnectionError(str(err) or type(err).__name__) from err

    async def async_get_bytes(self, path: str) -> tuple[bytes, str] | None:
        """Return body and content type of a binary resource, None for 404."""
        url = f"{self.base_url}{API_PREFIX}{path}"
        try:
            async with asyncio.timeout(REQUEST_TIMEOUT * 3):
                async with self._session.get(url, headers=self._headers) as resp:
                    if resp.status == 404:
                        return None
                    if resp.status != 200:
                        raise BleLocConnectionError(f"HTTP {resp.status} for {path}")
                    return await resp.read(), resp.content_type
        except (aiohttp.ClientError, TimeoutError) as err:
            raise BleLocConnectionError(str(err) or type(err).__name__) from err

    async def async_get_info(self) -> dict[str, Any]:
        """Return the Info object."""
        return await self._get("/info")

    async def async_get_state(self) -> dict[str, Any]:
        """Return the Snapshot object."""
        return await self._get("/state")

    async def async_adopt_node(self, node_id: str, name: str = "") -> dict[str, Any]:
        """Create the node or rotate its key; return the AdoptResult object."""
        result = await self._post(
            f"/nodes/{node_id}/adopt", {"name": name}, conflict=BleLocNodeConnectedError
        )
        if not isinstance(result, dict) or not isinstance(result.get("key"), str):
            raise BleLocConnectionError("Invalid adopt response")
        return result

    async def async_identify_node(self, node_id: str, seconds: int = 10) -> None:
        """Make the status LED of a node blink."""
        url = f"{self.base_url}{API_PREFIX}/nodes/{node_id}/identify"
        try:
            async with asyncio.timeout(REQUEST_TIMEOUT):
                async with self._session.post(
                    url, headers=self._headers, params={"seconds": str(seconds)}
                ) as resp:
                    if resp.status in (401, 403):
                        raise BleLocAuthError(f"API key rejected ({resp.status})")
                    if resp.status == 200:
                        return
                    try:
                        message = str((await resp.json()).get("error") or "")
                    except (aiohttp.ContentTypeError, ValueError, AttributeError):
                        message = ""
                    raise BleLocError(message or f"Unexpected status {resp.status}")
        except (aiohttp.ClientError, TimeoutError) as err:
            raise BleLocConnectionError(str(err) or type(err).__name__) from err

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


ADOPT_ATTEMPTS = 3
ADOPT_RETRY_DELAY = 1.5


async def async_send_node_adoption(
    session: aiohttp.ClientSession,
    host: str,
    port: int,
    data: dict[str, str],
) -> None:
    """Send key and server address to an unadopted node (POST /api/adopt).

    The node answers 200 and restarts, 400 for invalid input and 403 once adopted.
    """
    url = URL.build(scheme="http", host=host, port=port, path="/api/adopt")
    for attempt in range(ADOPT_ATTEMPTS):
        try:
            async with asyncio.timeout(REQUEST_TIMEOUT):
                async with session.post(url, data=data) as resp:
                    if resp.status == 200:
                        return
                    try:
                        body = await resp.json(content_type=None)
                        message = (
                            str(body.get("error") or "")
                            if isinstance(body, dict)
                            else ""
                        )
                    except ValueError:
                        message = ""
                    if resp.status == 403:
                        raise NodeAlreadyAdoptedError(message or "already adopted")
                    # A 400 without the node's JSON error comes from the web server
                    # itself: it lost the request body, common on weak Wi-Fi right
                    # after the node joined. The node applied nothing; send again.
                    if resp.status == 400 and not message and attempt + 1 < ADOPT_ATTEMPTS:
                        await asyncio.sleep(ADOPT_RETRY_DELAY)
                        continue
                    raise NodeError(message or f"HTTP {resp.status}")
        except (aiohttp.ClientError, TimeoutError) as err:
            raise NodeUnreachableError(str(err) or type(err).__name__) from err
