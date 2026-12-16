"""Setup of BLE-Loc nodes without Wi-Fi, found via Bluetooth."""

from __future__ import annotations

from collections.abc import Generator
from ipaddress import ip_address
import time
from typing import Any
from unittest.mock import AsyncMock, MagicMock, patch

from bleak.backends.device import BLEDevice
from bleak.backends.scanner import AdvertisementData
from bleak.exc import BleakError
from improv_ble_client import Error as ImprovErrorCode
from improv_ble_client.errors import ProvisioningFailed
import pytest

from homeassistant.components.bluetooth import BluetoothServiceInfoBleak
from homeassistant.config_entries import SOURCE_BLUETOOTH, SOURCE_ZEROCONF
from homeassistant.const import CONF_API_KEY, CONF_HOST, CONF_PORT
from homeassistant.core import HomeAssistant
from homeassistant.data_entry_flow import FlowResultType
from homeassistant.helpers.service_info.zeroconf import ZeroconfServiceInfo
from pytest_homeassistant_custom_component.common import MockConfigEntry

from .conftest import API_KEY, DOMAIN, FakeBleLocServer, FakeNode

NODE_ID = "240ac4abcdef"
BLE_ADDRESS = "24:0A:C4:AB:CD:F1"
SOURCE_IP = "192.168.1.5"
PASSWORD = "secret-123"
IMPROV_SERVICE = "00467768-6228-2272-4663-277478268000"
WIFI = {"wifi_ssid": "Home", "wifi_password": "wifi-pass-1"}


def _ble_info(
    node_id: str = NODE_ID,
    manufacturer_data: dict[int, bytes] | None = None,
    address: str = BLE_ADDRESS,
) -> BluetoothServiceInfoBleak:
    if manufacturer_data is None:
        manufacturer_data = {0xFFFF: bytes.fromhex(node_id)}
    device = BLEDevice(address, None, None)
    advertisement = AdvertisementData(
        local_name=None,
        manufacturer_data=manufacturer_data,
        service_data={},
        service_uuids=[IMPROV_SERVICE],
        tx_power=-127,
        rssi=-60,
        platform_data=(),
    )
    return BluetoothServiceInfoBleak(
        name=address,
        address=address,
        rssi=-60,
        manufacturer_data=manufacturer_data,
        service_data={},
        service_uuids=[IMPROV_SERVICE],
        source="local",
        device=device,
        advertisement=advertisement,
        connectable=True,
        time=time.monotonic(),
        tx_power=-127,
    )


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


@pytest.fixture
def mock_ble() -> Generator[dict[str, MagicMock]]:
    """Bluetooth device lookup, match history and the Wi-Fi provisioning client."""
    with (
        patch(
            "homeassistant.components.bluetooth.async_ble_device_from_address",
            return_value=BLEDevice(BLE_ADDRESS, None, None),
        ) as lookup,
        patch(
            "homeassistant.components.bluetooth.async_clear_address_from_match_history"
        ) as clear,
        patch("custom_components.bleloc.config_flow.ImprovBLEClient") as client_cls,
        patch("custom_components.bleloc.config_flow.NODE_HTTP_RETRY_DELAY", 0),
    ):
        yield {"lookup": lookup, "clear": clear, "client": client_cls}


def _redirect_to(mock_ble: dict[str, MagicMock], node: FakeNode) -> AsyncMock:
    provision = AsyncMock(return_value=f"http://{node.host}:{node.port}/")
    mock_ble["client"].return_value.provision = provision
    return provision


async def _add_server(hass: HomeAssistant, server: FakeBleLocServer) -> MockConfigEntry:
    entry = MockConfigEntry(
        domain=DOMAIN,
        title="BLE-Loc Test",
        unique_id="c0ffee12",
        data={CONF_HOST: server.host, CONF_PORT: server.port, CONF_API_KEY: API_KEY},
    )
    entry.add_to_hass(hass)
    assert await hass.config_entries.async_setup(entry.entry_id)
    await hass.async_block_till_done()
    return entry


async def _discover(
    hass: HomeAssistant, info: BluetoothServiceInfoBleak
) -> dict[str, Any]:
    return await hass.config_entries.flow.async_init(
        DOMAIN, context={"source": SOURCE_BLUETOOTH}, data=info
    )


async def _submit(
    hass: HomeAssistant, flow_id: str, user_input: dict[str, Any]
) -> dict[str, Any]:
    """Submit the Wi-Fi form and return the result after the progress step."""
    result = await hass.config_entries.flow.async_configure(flow_id, user_input)
    assert result["type"] is FlowResultType.SHOW_PROGRESS
    assert result["progress_action"] == "provisioning"
    await hass.async_block_till_done()
    return await hass.config_entries.flow.async_configure(flow_id)


def _suggested(result: dict[str, Any]) -> dict[str, Any]:
    return {
        str(key): (key.description or {}).get("suggested_value")
        for key in result["data_schema"].schema
    }


async def test_bluetooth_setup_and_adoption(
    hass: HomeAssistant,
    fake_server: FakeBleLocServer,
    fake_node: FakeNode,
    mock_ble: dict[str, MagicMock],
    mock_source_ip: AsyncMock,
) -> None:
    """Wi-Fi over Bluetooth, then adoption; settings are offered for the next node."""
    entry = await _add_server(hass, fake_server)
    provision = _redirect_to(mock_ble, fake_node)

    result = await _discover(hass, _ble_info())
    assert result["type"] is FlowResultType.FORM
    assert result["step_id"] == "node_wifi"
    assert list(_suggested(result)) == [
        "wifi_ssid",
        "wifi_password",
        "name",
        "admin_password",
    ]
    flow = next(
        f
        for f in hass.config_entries.flow.async_progress()
        if f["flow_id"] == result["flow_id"]
    )
    assert flow["context"]["title_placeholders"] == {"name": "BLE-Loc node ABCDEF"}
    assert flow["context"]["unique_id"] == f"node_{NODE_ID}"

    result = await _submit(
        hass, result["flow_id"], {**WIFI, "name": "Flur", "admin_password": PASSWORD}
    )
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "node_adopted"

    provision.assert_awaited_once_with("Home", "wifi-pass-1", None)
    mock_ble["lookup"].assert_called_once_with(hass, BLE_ADDRESS, connectable=True)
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
    mock_source_ip.assert_awaited_once_with(hass, target_ip=fake_node.host)
    mock_ble["clear"].assert_called_once_with(hass, BLE_ADDRESS)
    assert entry.data["wifi_ssid"] == "Home"
    assert entry.data["wifi_password"] == "wifi-pass-1"
    assert entry.data["node_admin_password"] == PASSWORD

    # Second node: Wi-Fi prefilled, no password field.
    second = "240ac4000002"
    result = await _discover(hass, _ble_info(second, address="24:0A:C4:00:00:04"))
    assert _suggested(result) == {
        "wifi_ssid": "Home",
        "wifi_password": "wifi-pass-1",
        "name": "",
    }
    result = await _submit(hass, result["flow_id"], WIFI)
    assert result["reason"] == "node_adopted"
    assert fake_node.requests[-1]["admin"] == PASSWORD
    assert "name" not in fake_node.requests[-1]


async def test_wifi_failure_returns_to_form(
    hass: HomeAssistant,
    fake_server: FakeBleLocServer,
    fake_node: FakeNode,
    mock_ble: dict[str, MagicMock],
) -> None:
    """Wrong Wi-Fi settings show an error; nothing is stored or adopted."""
    entry = await _add_server(hass, fake_server)
    client = mock_ble["client"].return_value
    client.provision = AsyncMock(
        side_effect=ProvisioningFailed(ImprovErrorCode.UNABLE_TO_CONNECT)
    )

    result = await _discover(hass, _ble_info())
    user_input = {**WIFI, "admin_password": PASSWORD}
    result = await _submit(hass, result["flow_id"], user_input)
    assert result["type"] is FlowResultType.FORM
    assert result["step_id"] == "node_wifi"
    assert result["errors"] == {"base": "wifi_unable_to_connect"}
    assert _suggested(result)["wifi_ssid"] == "Home"
    assert fake_server.adopt_requests == []
    assert "wifi_ssid" not in entry.data
    mock_ble["clear"].assert_not_called()

    _redirect_to(mock_ble, fake_node)
    result = await _submit(hass, result["flow_id"], user_input)
    assert result["reason"] == "node_adopted"


@pytest.mark.parametrize(
    ("device", "provision_error"),
    [(None, None), (BLEDevice(BLE_ADDRESS, None, None), BleakError("timeout"))],
)
async def test_bluetooth_errors(
    hass: HomeAssistant,
    fake_server: FakeBleLocServer,
    mock_ble: dict[str, MagicMock],
    device: BLEDevice | None,
    provision_error: Exception | None,
) -> None:
    """Node out of range or a failing connection shows ble_error."""
    await _add_server(hass, fake_server)
    mock_ble["lookup"].return_value = device
    mock_ble["client"].return_value.provision = AsyncMock(side_effect=provision_error)

    result = await _discover(hass, _ble_info())
    result = await _submit(
        hass, result["flow_id"], {**WIFI, "admin_password": PASSWORD}
    )
    assert result["type"] is FlowResultType.FORM
    assert result["errors"] == {"base": "ble_error"}
    assert result["description_placeholders"]["error"]


async def test_adoption_retry_skips_wifi(
    hass: HomeAssistant,
    fake_server: FakeBleLocServer,
    fake_node: FakeNode,
    mock_ble: dict[str, MagicMock],
) -> None:
    """If the server fails after Wi-Fi setup, a retry only repeats the adoption."""
    await _add_server(hass, fake_server)
    provision = _redirect_to(mock_ble, fake_node)
    fake_server.adopt_status = 500

    result = await _discover(hass, _ble_info())
    user_input = {**WIFI, "admin_password": PASSWORD}
    result = await _submit(hass, result["flow_id"], user_input)
    assert result["errors"] == {"base": "cannot_connect"}
    assert fake_node.requests == []

    fake_server.adopt_status = 200
    result = await _submit(hass, result["flow_id"], user_input)
    assert result["reason"] == "node_adopted"
    provision.assert_awaited_once()


async def test_form_validation(
    hass: HomeAssistant, fake_server: FakeBleLocServer, mock_ble: dict[str, MagicMock]
) -> None:
    """Invalid SSID, Wi-Fi password and admin password are rejected before setup."""
    await _add_server(hass, fake_server)
    result = await _discover(hass, _ble_info())
    result = await hass.config_entries.flow.async_configure(
        result["flow_id"],
        {"wifi_ssid": "x" * 33, "wifi_password": "short", "admin_password": "1"},
    )
    assert result["type"] is FlowResultType.FORM
    assert result["errors"] == {
        "wifi_ssid": "invalid_ssid",
        "wifi_password": "invalid_wifi_password",
        "admin_password": "invalid_password",
    }
    mock_ble["client"].assert_not_called()


@pytest.mark.parametrize(
    "manufacturer_data", [{}, {0xFFFF: b"\x24\x0a"}, {0x004C: bytes(6)}]
)
async def test_missing_manufacturer_data(
    hass: HomeAssistant, manufacturer_data: dict[int, bytes]
) -> None:
    """Without the node id in the manufacturer data the flow aborts."""
    result = await _discover(hass, _ble_info(manufacturer_data=manufacturer_data))
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "not_supported"


async def test_bluetooth_flow_blocks_zeroconf_flow(
    hass: HomeAssistant, fake_server: FakeBleLocServer, fake_node: FakeNode
) -> None:
    """One flow per node: the node's mDNS discovery does not add a second card."""
    await _add_server(hass, fake_server)
    result = await _discover(hass, _ble_info())
    assert result["type"] is FlowResultType.FORM

    result = await hass.config_entries.flow.async_init(
        DOMAIN,
        context={"source": SOURCE_ZEROCONF},
        data=ZeroconfServiceInfo(
            ip_address=ip_address(fake_node.host),
            ip_addresses=[ip_address(fake_node.host)],
            hostname=f"bleloc-{NODE_ID}.local.",
            name=f"bleloc-{NODE_ID}._bleloc-node._tcp.local.",
            port=fake_node.port,
            type="_bleloc-node._tcp.local.",
            properties={"id": NODE_ID, "adopted": "0"},
        ),
    )
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "already_in_progress"
    flows = hass.config_entries.flow.async_progress_by_handler(DOMAIN)
    assert [f["context"]["source"] for f in flows] == [SOURCE_BLUETOOTH]


async def test_bluetooth_without_server(hass: HomeAssistant) -> None:
    """Without a server the node is listed, but opening it explains the abort."""
    result = await _discover(hass, _ble_info())
    assert result["step_id"] == "node_confirm"
    result = await hass.config_entries.flow.async_configure(result["flow_id"])
    assert result["type"] is FlowResultType.ABORT
    assert result["reason"] == "no_server"
