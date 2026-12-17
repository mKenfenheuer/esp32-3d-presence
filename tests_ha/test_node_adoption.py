"""Adoption of unadopted BLE-Loc nodes found via _bleloc-node._tcp.local."""

from __future__ import annotations

from collections.abc import Generator
from ipaddress import ip_address
import socket
from typing import Any
from unittest.mock import AsyncMock, patch

import aiohttp
import pytest

from homeassistant.config_entries import SOURCE_IGNORE, SOURCE_ZEROCONF
from homeassistant.const import CONF_API_KEY, CONF_HOST, CONF_PORT
from homeassistant.core import HomeAssistant
from homeassistant.data_entry_flow import FlowResultType
from homeassistant.helpers.service_info.zeroconf import ZeroconfServiceInfo
from pytest_homeassistant_custom_component.common import MockConfigEntry

from custom_components.bleloc import api
from custom_components.bleloc.config_flow import _is_loopback

from .conftest import API_KEY, DOMAIN, FakeBleLocServer, FakeNode

NODE_ID = "240ac4abcdef"
SOURCE_IP = "192.168.1.5"
PASSWORD = "secret-123"


@pytest.fixture(autouse=True)
def mock_setup_entry() -> Generator[None]:
    """Server entries load without connecting; the flow only needs them loaded."""
    with (
        patch("custom_components.bleloc.async_setup_entry", return_value=True),
        patch("custom_components.bleloc.async_unload_entry", return_value=True),
    ):
        yield


@pytest.fixture(autouse=True)
def mock_source_ip() -> Generator[AsyncMock]:
    """Address Home Assistant uses to reach the node."""
    with patch(
        "custom_components.bleloc.config_flow.async_get_source_ip",
        AsyncMock(return_value=SOURCE_IP),
    ) as mock:
        yield mock


async def _add_server(
    hass: HomeAssistant,
    server: FakeBleLocServer,
    unique_id: str = "c0ffee12",
    title: str = "BLE-Loc Test",
) -> MockConfigEntry:
    entry = MockConfigEntry(
        domain=DOMAIN,
        title=title,
        unique_id=unique_id,
        data={CONF_HOST: server.host, CONF_PORT: server.port, CONF_API_KEY: API_KEY},
    )
    entry.add_to_hass(hass)
    assert await hass.config_entries.async_setup(entry.entry_id)
    await hass.async_block_till_done()
    return entry


def _node_info(
    node: FakeNode, node_id: str = NODE_ID, **props: str
) -> ZeroconfServiceInfo:
    properties = {"id": node_id, "adopted": "0", "board": "esp32-c3", "fw": "0.2.0"}
    properties["name"] = ""
    properties.update(props)
    return ZeroconfServiceInfo(
        ip_address=ip_address(node.host),
        ip_addresses=[ip_address(node.host)],
        hostname=f"bleloc-{node_id}.local.",
        name=f"bleloc-{node_id}._bleloc-node._tcp.local.",
        port=node.port,
        type="_bleloc-node._tcp.local.",
        properties=properties,
    )


async def _discover(hass: HomeAssistant, info: ZeroconfServiceInfo) -> dict[str, Any]:
    return await hass.config_entries.flow.async_init(
        DOMAIN, context={"source": SOURCE_ZEROCONF}, data=info
    )


def _fields(result: dict[str, Any]) -> list[str]:
    return [str(key) for key in result["data_schema"].schema]


async def _to_adopt_form(
    hass: HomeAssistant, info: ZeroconfServiceInfo
) -> dict[str, Any]:
    # With a single server the discovery opens the adopt form directly.
    result = await _discover(hass, info)
    assert result["type"] is FlowResultType.FORM
    assert result["step_id"] == "node_adopt"
    return result


async def test_adopt_asks_password_once_and_stores_it(
    hass: HomeAssistant,
    fake_server: FakeBleLocServer,
    fake_node: FakeNode,
    mock_source_ip: AsyncMock,
) -> None:
    """First node asks for the admin password; the second node reuses it."""
    entry = await _add_server(hass, fake_server)

    result = await _discover(hass, _node_info(fake_node, name="Flur"))
    assert result["type"] is FlowResultType.FORM
    assert result["step_id"] == "node_adopt"
    assert _fields(result) == ["name", "admin_password"]
    assert result["description_placeholders"]["details"] == (
        f"{fake_node.host} · esp32-c3 · 0.2.0"
    )
    flow = next(
        f
        for f in hass.config_entries.flow.async_progress()
        if f["flow_id"] == result["flow_id"]
    )
    assert flow["context"]["title_placeholders"] == {"name": "BLE-Loc node ABCDEF"}
    assert flow["context"]["unique_id"] == f"node_{NODE_ID}"

    # Reopening the dialog renders the same form again.
    result = await hass.config_entries.flow.async_configure(result["flow_id"])
    assert result["step_id"] == "node_adopt"

    result = await hass.config_entries.flow.async_configure(
        result["flow_id"], {"name": "Flur", "admin_password": "short"}
    )
    assert result["type"] is FlowResultType.FORM
    assert result["errors"] == {"admin_password": "invalid_password"}
    assert fake_server.adopt_requests == []

    result = await hass.config_entries.flow.async_configure(
        result["flow_id"], {"name": "Flur", "admin_password": PASSWORD}
    )
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "node_adopted"
    assert fake_server.adopt_requests == [(NODE_ID, {"name": "Flur"})]
    assert fake_node.requests == [
        {
            "key": fake_server.adopted_keys[NODE_ID],
            "server_host": SOURCE_IP,
            "server_port": "47900",
            "name": "Flur",
            "admin": PASSWORD,
        }
    ]
    # The entry stores 127.0.0.1; the node gets the address HA reaches it from.
    mock_source_ip.assert_awaited_once_with(hass, target_ip=fake_node.host)
    assert entry.data["node_admin_password"] == PASSWORD

    second = "240ac4000002"
    result = await _to_adopt_form(hass, _node_info(fake_node, second))
    assert _fields(result) == ["name"]
    result = await hass.config_entries.flow.async_configure(result["flow_id"], {})
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "node_adopted"
    assert fake_server.adopt_requests[-1] == (second, {"name": ""})
    assert fake_node.requests[-1] == {
        "key": fake_server.adopted_keys[second],
        "server_host": SOURCE_IP,
        "server_port": "47900",
        "admin": PASSWORD,
    }


async def test_no_server(hass: HomeAssistant, fake_node: FakeNode) -> None:
    """Without a server the node is listed, but opening it explains the abort."""
    result = await _discover(hass, _node_info(fake_node))
    assert result["type"] is FlowResultType.FORM
    assert result["step_id"] == "node_confirm"

    # The frontend reloads the step when the user opens the discovered flow.
    result = await hass.config_entries.flow.async_configure(result["flow_id"])
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "no_server"
    assert fake_node.requests == []


async def test_server_set_up_after_discovery(
    hass: HomeAssistant, fake_server: FakeBleLocServer, fake_node: FakeNode
) -> None:
    """A node found before the server opens the adopt form once a server exists."""
    result = await _discover(hass, _node_info(fake_node))
    assert result["step_id"] == "node_confirm"
    assert _fields(result) == []
    await _add_server(hass, fake_server)
    result = await hass.config_entries.flow.async_configure(result["flow_id"])
    assert result["type"] is FlowResultType.FORM
    assert result["step_id"] == "node_adopt"


async def test_several_servers_select_one(
    hass: HomeAssistant, fake_server: FakeBleLocServer, fake_node: FakeNode
) -> None:
    """With several servers the user picks one; its password is stored there."""
    first = await _add_server(hass, fake_server)
    second = await _add_server(hass, fake_server, "c0ffee34", "BLE-Loc Two")
    first_data = dict(first.data)

    result = await _discover(hass, _node_info(fake_node))
    assert _fields(result) == ["server"]
    result = await hass.config_entries.flow.async_configure(
        result["flow_id"], {"server": second.entry_id}
    )
    assert result["step_id"] == "node_adopt"
    assert result["description_placeholders"]["server"] == "BLE-Loc Two"
    result = await hass.config_entries.flow.async_configure(
        result["flow_id"], {"admin_password": PASSWORD}
    )
    assert result["reason"] == "node_adopted"
    assert second.data["node_admin_password"] == PASSWORD
    assert dict(first.data) == first_data


async def test_node_already_adopted(
    hass: HomeAssistant, fake_server: FakeBleLocServer, fake_node: FakeNode
) -> None:
    """HTTP 403 from the node aborts; the password is not stored."""
    entry = await _add_server(hass, fake_server)
    fake_node.status = 403
    fake_node.error = "already adopted"
    result = await _to_adopt_form(hass, _node_info(fake_node))
    result = await hass.config_entries.flow.async_configure(
        result["flow_id"], {"admin_password": PASSWORD}
    )
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "already_adopted"
    assert "node_admin_password" not in entry.data


async def test_discovery_with_adopted_flag_aborts(
    hass: HomeAssistant, fake_node: FakeNode
) -> None:
    """A node that reports adopted=1 is not offered."""
    result = await _discover(hass, _node_info(fake_node, adopted="1"))
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "already_adopted"


async def test_node_error_shows_node_message(
    hass: HomeAssistant, fake_server: FakeBleLocServer, fake_node: FakeNode
) -> None:
    """HTTP 400 from the node shows node_error with its message; a retry works."""
    entry = await _add_server(hass, fake_server)
    fake_node.status = 400
    fake_node.error = "invalid key"
    result = await _to_adopt_form(hass, _node_info(fake_node))
    result = await hass.config_entries.flow.async_configure(
        result["flow_id"], {"admin_password": PASSWORD}
    )
    assert result["type"] is FlowResultType.FORM
    assert result["errors"] == {"base": "node_error"}
    assert result["description_placeholders"]["error"] == "invalid key"
    assert "node_admin_password" not in entry.data

    fake_node.status = 200
    result = await hass.config_entries.flow.async_configure(
        result["flow_id"], {"admin_password": PASSWORD}
    )
    assert result["reason"] == "node_adopted"


async def test_node_unreachable(
    hass: HomeAssistant, fake_server: FakeBleLocServer, fake_node: FakeNode
) -> None:
    """A node that does not answer shows node_error."""
    await _add_server(hass, fake_server)
    info = _node_info(fake_node)
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        info.port = sock.getsockname()[1]
    result = await _to_adopt_form(hass, info)
    result = await hass.config_entries.flow.async_configure(
        result["flow_id"], {"admin_password": PASSWORD}
    )
    assert result["type"] is FlowResultType.FORM
    assert result["errors"] == {"base": "node_error"}
    assert result["description_placeholders"]["error"]


async def test_server_unreachable(
    hass: HomeAssistant, fake_server: FakeBleLocServer, fake_node: FakeNode
) -> None:
    """A failing server shows cannot_connect and the node is not contacted."""
    await _add_server(hass, fake_server)
    fake_server.adopt_status = 500
    result = await _to_adopt_form(hass, _node_info(fake_node))
    result = await hass.config_entries.flow.async_configure(
        result["flow_id"], {"admin_password": PASSWORD}
    )
    assert result["type"] is FlowResultType.FORM
    assert result["errors"] == {"base": "cannot_connect"}
    assert fake_node.requests == []

    await fake_server.server.close()
    fake_server.adopt_status = 200
    result = await hass.config_entries.flow.async_configure(
        result["flow_id"], {"admin_password": PASSWORD}
    )
    assert result["errors"] == {"base": "cannot_connect"}
    assert fake_node.requests == []


async def test_duplicate_and_ignored_nodes(
    hass: HomeAssistant, fake_server: FakeBleLocServer, fake_node: FakeNode
) -> None:
    """One flow per node; an ignored node is not offered again."""
    await _add_server(hass, fake_server)
    result = await _discover(hass, _node_info(fake_node))
    assert result["type"] is FlowResultType.FORM
    result = await _discover(hass, _node_info(fake_node))
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "already_in_progress"

    MockConfigEntry(
        domain=DOMAIN, unique_id="node_240ac4000009", source=SOURCE_IGNORE
    ).add_to_hass(hass)
    result = await _discover(hass, _node_info(fake_node, "240ac4000009"))
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "already_configured"


async def test_invalid_node_discovery(hass: HomeAssistant, fake_node: FakeNode) -> None:
    """A node without a valid id aborts."""
    result = await _discover(hass, _node_info(fake_node, "xyz"))
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "invalid_discovery"


@pytest.mark.parametrize(
    ("host", "expected"),
    [
        ("127.0.0.1", True),
        ("localhost", True),
        ("::1", True),
        ("192.168.1.20", False),
        ("bleloc.local", False),
    ],
)
def test_is_loopback(host: str, expected: bool) -> None:
    """Loopback hosts are replaced by the source address for the node."""
    assert _is_loopback(host) is expected


async def test_server_refuses_connected_node(
    hass: HomeAssistant, fake_server: FakeBleLocServer, fake_node: FakeNode
) -> None:
    """HTTP 409 from the server: the node is connected, nothing is sent to it."""
    entry = await _add_server(hass, fake_server)
    fake_server.adopt_status = 409
    result = await _to_adopt_form(hass, _node_info(fake_node))
    result = await hass.config_entries.flow.async_configure(
        result["flow_id"], {"admin_password": PASSWORD}
    )
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "already_adopted"
    assert fake_node.requests == []
    assert "node_admin_password" not in entry.data


async def test_adoption_retries_a_lost_request_body(fake_node: FakeNode) -> None:
    """A plain 400 of the node's web server is sent again; the node's own 400 is not."""
    async with aiohttp.ClientSession() as session:
        with patch.object(api, "ADOPT_RETRY_DELAY", 0):
            fake_node.bare_400 = 1
            await api.async_send_node_adoption(
                session, fake_node.host, fake_node.port, {"key": "k"}
            )
            assert fake_node.requests == [{"key": "k"}]

            fake_node.status, fake_node.error = 400, "bad key"
            with pytest.raises(api.NodeError, match="bad key"):
                await api.async_send_node_adoption(
                    session, fake_node.host, fake_node.port, {"key": "k"}
                )
            assert len(fake_node.requests) == 2
