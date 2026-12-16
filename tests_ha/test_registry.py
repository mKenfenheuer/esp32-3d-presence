"""Home Assistant floors and areas reach the server for the selects in its web UI."""

from __future__ import annotations

from datetime import timedelta

from homeassistant.core import HomeAssistant
from homeassistant.helpers import area_registry as ar, floor_registry as fr
from homeassistant.util import dt as dt_util
from pytest_homeassistant_custom_component.common import async_fire_time_changed

from .conftest import FakeBleLocServer
from .test_init import setup, wait_for


async def test_registry_is_pushed(hass: HomeAssistant, fake_server: FakeBleLocServer, config_entry) -> None:
    """Setup sends floors and areas; a new area is sent again after a short pause."""
    floor = fr.async_get(hass).async_create("Dachgeschoss", level=2)
    ar.async_get(hass).async_create("Büro", floor_id=floor.floor_id)
    await setup(hass, fake_server, config_entry)

    assert fake_server.registry_pushes
    first = fake_server.registry_pushes[-1]
    assert {"floor_id": floor.floor_id, "name": "Dachgeschoss", "level": 2, "icon": None} in first["floors"]
    buero = next(a for a in first["areas"] if a["name"] == "Büro")
    assert buero["floor_id"] == floor.floor_id

    count = len(fake_server.registry_pushes)
    ar.async_get(hass).async_create("Garten")
    await hass.async_block_till_done()
    async_fire_time_changed(hass, dt_util.utcnow() + timedelta(seconds=3))
    await wait_for(hass, lambda: len(fake_server.registry_pushes) > count)
    assert any(a["name"] == "Garten" for a in fake_server.registry_pushes[-1]["areas"])
