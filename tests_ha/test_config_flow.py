"""Config flow tests for BLE-Loc."""

from __future__ import annotations

from ipaddress import ip_address
import socket
from unittest.mock import patch

import pytest

from homeassistant.config_entries import SOURCE_HASSIO, SOURCE_USER, SOURCE_ZEROCONF
from homeassistant.const import CONF_API_KEY, CONF_HOST, CONF_PORT
from homeassistant.core import HomeAssistant
from homeassistant.data_entry_flow import FlowResultType
from homeassistant.helpers.service_info.hassio import HassioServiceInfo
from homeassistant.helpers.service_info.zeroconf import ZeroconfServiceInfo

from .conftest import API_KEY, DOMAIN, SERVER_ID, FakeBleLocServer


@pytest.fixture(autouse=True)
def mock_setup_entry():
    """Do not set up the entry after the flow; flows are tested in isolation."""
    with patch("custom_components.bleloc.async_setup_entry", return_value=True) as mock:
        yield mock


def _free_port() -> int:
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


def _zeroconf(
    server: FakeBleLocServer, properties: dict[str, str]
) -> ZeroconfServiceInfo:
    return ZeroconfServiceInfo(
        ip_address=ip_address(server.host),
        ip_addresses=[ip_address(server.host)],
        hostname="bleloc.local.",
        name="BLE-Loc._bleloc._tcp.local.",
        port=server.port,
        type="_bleloc._tcp.local.",
        properties=properties,
    )


async def test_user_flow(hass: HomeAssistant, fake_server: FakeBleLocServer) -> None:
    """Manual setup creates an entry with the server id as unique id."""
    result = await hass.config_entries.flow.async_init(
        DOMAIN, context={"source": SOURCE_USER}
    )
    assert result["type"] is FlowResultType.FORM
    assert result["step_id"] == "user"

    result = await hass.config_entries.flow.async_configure(
        result["flow_id"],
        {
            CONF_HOST: fake_server.host,
            CONF_PORT: fake_server.port,
            CONF_API_KEY: API_KEY,
        },
    )
    assert result["type"] is FlowResultType.CREATE_ENTRY
    assert result["title"] == "BLE-Loc Test"
    assert result["data"] == {
        CONF_HOST: fake_server.host,
        CONF_PORT: fake_server.port,
        CONF_API_KEY: API_KEY,
    }
    assert result["result"].unique_id == SERVER_ID


async def test_user_flow_invalid_auth(
    hass: HomeAssistant, fake_server: FakeBleLocServer
) -> None:
    """A wrong key shows invalid_auth and the user can retry."""
    result = await hass.config_entries.flow.async_init(
        DOMAIN, context={"source": SOURCE_USER}
    )
    result = await hass.config_entries.flow.async_configure(
        result["flow_id"],
        {
            CONF_HOST: fake_server.host,
            CONF_PORT: fake_server.port,
            CONF_API_KEY: "wrong",
        },
    )
    assert result["type"] is FlowResultType.FORM
    assert result["errors"] == {"base": "invalid_auth"}

    result = await hass.config_entries.flow.async_configure(
        result["flow_id"],
        {
            CONF_HOST: fake_server.host,
            CONF_PORT: fake_server.port,
            CONF_API_KEY: API_KEY,
        },
    )
    assert result["type"] is FlowResultType.CREATE_ENTRY


async def test_user_flow_cannot_connect(hass: HomeAssistant) -> None:
    """An unreachable server shows cannot_connect."""
    result = await hass.config_entries.flow.async_init(
        DOMAIN, context={"source": SOURCE_USER}
    )
    result = await hass.config_entries.flow.async_configure(
        result["flow_id"],
        {CONF_HOST: "127.0.0.1", CONF_PORT: _free_port(), CONF_API_KEY: API_KEY},
    )
    assert result["type"] is FlowResultType.FORM
    assert result["errors"] == {"base": "cannot_connect"}


async def test_user_flow_already_configured(
    hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry
) -> None:
    """The same server cannot be added twice."""
    config_entry.add_to_hass(hass)
    result = await hass.config_entries.flow.async_init(
        DOMAIN, context={"source": SOURCE_USER}
    )
    result = await hass.config_entries.flow.async_configure(
        result["flow_id"],
        {
            CONF_HOST: fake_server.host,
            CONF_PORT: fake_server.port,
            CONF_API_KEY: API_KEY,
        },
    )
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "already_configured"


async def test_zeroconf_flow(
    hass: HomeAssistant, fake_server: FakeBleLocServer
) -> None:
    """Zeroconf discovery asks only for the API key."""
    result = await hass.config_entries.flow.async_init(
        DOMAIN,
        context={"source": SOURCE_ZEROCONF},
        data=_zeroconf(fake_server, {"id": SERVER_ID, "version": "0.1.0"}),
    )
    assert result["type"] is FlowResultType.FORM
    assert result["step_id"] == "zeroconf_confirm"

    result = await hass.config_entries.flow.async_configure(
        result["flow_id"], {CONF_API_KEY: "wrong"}
    )
    assert result["errors"] == {"base": "invalid_auth"}

    result = await hass.config_entries.flow.async_configure(
        result["flow_id"], {CONF_API_KEY: API_KEY}
    )
    assert result["type"] is FlowResultType.CREATE_ENTRY
    assert result["data"][CONF_PORT] == fake_server.port
    assert result["result"].unique_id == SERVER_ID


async def test_zeroconf_updates_existing_entry(
    hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry
) -> None:
    """A known server with a new address updates the entry and aborts."""
    config_entry.add_to_hass(hass)
    info = _zeroconf(fake_server, {"id": SERVER_ID})
    info.port = 9999
    result = await hass.config_entries.flow.async_init(
        DOMAIN, context={"source": SOURCE_ZEROCONF}, data=info
    )
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "already_configured"
    assert config_entry.data[CONF_PORT] == 9999


async def test_zeroconf_without_id(
    hass: HomeAssistant, fake_server: FakeBleLocServer
) -> None:
    """Discovery without TXT id aborts."""
    result = await hass.config_entries.flow.async_init(
        DOMAIN, context={"source": SOURCE_ZEROCONF}, data=_zeroconf(fake_server, {})
    )
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "invalid_discovery"


async def test_hassio_flow(hass: HomeAssistant, fake_server: FakeBleLocServer) -> None:
    """Supervisor discovery needs a single confirmation."""
    result = await hass.config_entries.flow.async_init(
        DOMAIN,
        context={"source": SOURCE_HASSIO},
        data=HassioServiceInfo(
            config={
                "host": fake_server.host,
                "port": fake_server.port,
                "api_key": API_KEY,
                "id": SERVER_ID,
            },
            name="BLE-Loc",
            slug="bleloc",
            uuid="1234",
        ),
    )
    assert result["type"] is FlowResultType.FORM
    assert result["step_id"] == "hassio_confirm"

    result = await hass.config_entries.flow.async_configure(result["flow_id"], {})
    assert result["type"] is FlowResultType.CREATE_ENTRY
    assert result["data"] == {
        CONF_HOST: fake_server.host,
        CONF_PORT: fake_server.port,
        CONF_API_KEY: API_KEY,
    }
    assert result["result"].unique_id == SERVER_ID


def _hassio(server: FakeBleLocServer) -> HassioServiceInfo:
    return HassioServiceInfo(
        config={
            "host": server.host,
            "port": server.port,
            "api_key": API_KEY,
            "id": SERVER_ID,
        },
        name="BLE-Loc",
        slug="bleloc",
        uuid="1234",
    )


async def test_hassio_flow_replaces_zeroconf_flow(
    hass: HomeAssistant, fake_server: FakeBleLocServer
) -> None:
    """The app shows up via mDNS first: the Supervisor flow takes its place."""
    zeroconf = await hass.config_entries.flow.async_init(
        DOMAIN,
        context={"source": SOURCE_ZEROCONF},
        data=_zeroconf(fake_server, {"id": SERVER_ID}),
    )
    assert zeroconf["step_id"] == "zeroconf_confirm"

    hassio = await hass.config_entries.flow.async_init(
        DOMAIN, context={"source": SOURCE_HASSIO}, data=_hassio(fake_server)
    )
    assert hassio["step_id"] == "hassio_confirm"
    flows = hass.config_entries.flow.async_progress_by_handler(DOMAIN)
    assert [flow["flow_id"] for flow in flows] == [hassio["flow_id"]]


async def test_zeroconf_flow_gives_way_to_hassio_flow(
    hass: HomeAssistant, fake_server: FakeBleLocServer
) -> None:
    """mDNS after the Supervisor discovery does not add a second card."""
    hassio = await hass.config_entries.flow.async_init(
        DOMAIN, context={"source": SOURCE_HASSIO}, data=_hassio(fake_server)
    )
    assert hassio["step_id"] == "hassio_confirm"

    zeroconf = await hass.config_entries.flow.async_init(
        DOMAIN,
        context={"source": SOURCE_ZEROCONF},
        data=_zeroconf(fake_server, {"id": SERVER_ID}),
    )
    assert zeroconf["type"] is FlowResultType.ABORT
    assert zeroconf["reason"] == "already_in_progress"
    flows = hass.config_entries.flow.async_progress_by_handler(DOMAIN)
    assert [flow["flow_id"] for flow in flows] == [hassio["flow_id"]]


async def test_hassio_flow_cannot_connect(hass: HomeAssistant) -> None:
    """Confirmation fails cleanly if the app is not reachable."""
    result = await hass.config_entries.flow.async_init(
        DOMAIN,
        context={"source": SOURCE_HASSIO},
        data=HassioServiceInfo(
            config={
                "host": "127.0.0.1",
                "port": _free_port(),
                "api_key": API_KEY,
                "id": SERVER_ID,
            },
            name="BLE-Loc",
            slug="bleloc",
            uuid="1234",
        ),
    )
    result = await hass.config_entries.flow.async_configure(result["flow_id"], {})
    assert result["type"] is FlowResultType.FORM
    assert result["errors"] == {"base": "cannot_connect"}


async def test_reauth_flow(
    hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry
) -> None:
    """Reauth stores the new API key."""
    config_entry.add_to_hass(hass)
    fake_server.api_key = "new-key"
    result = await config_entry.start_reauth_flow(hass)
    assert result["type"] is FlowResultType.FORM
    assert result["step_id"] == "reauth_confirm"

    result = await hass.config_entries.flow.async_configure(
        result["flow_id"], {CONF_API_KEY: "still-wrong"}
    )
    assert result["errors"] == {"base": "invalid_auth"}

    result = await hass.config_entries.flow.async_configure(
        result["flow_id"], {CONF_API_KEY: "new-key"}
    )
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "reauth_successful"
    assert config_entry.data[CONF_API_KEY] == "new-key"
