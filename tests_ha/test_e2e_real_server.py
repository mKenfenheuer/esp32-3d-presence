"""End-to-end test against a running BLE-Loc server with the simulated demo house.

Skipped unless BLELOC_E2E_HOST, BLELOC_E2E_PORT and BLELOC_E2E_KEY are set. Start the
server like this (from server/src/BleLoc.Server):

    BleLoc__DataDir=/tmp/bleloc-e2e BleLoc__HttpPort=18080 BleLoc__UdpPort=47998 \
    BleLoc__MdnsEnabled=false BleLoc__BootstrapApiKey=blk_e2e_test_key_0123456789 \
    BleLoc__Simulation__Enabled=true \
    BleLoc__Simulation__Scenario=../../scenarios/demo-house.json dotnet run
"""

from __future__ import annotations

import asyncio
import os

import pytest
from homeassistant.config_entries import ConfigEntryState
from homeassistant.const import CONF_API_KEY, CONF_HOST, CONF_PORT, STATE_HOME, STATE_ON
from homeassistant.core import HomeAssistant
from homeassistant.helpers import entity_registry as er
from pytest_homeassistant_custom_component.common import MockConfigEntry

HOST = os.environ.get("BLELOC_E2E_HOST")
PORT = os.environ.get("BLELOC_E2E_PORT")
KEY = os.environ.get("BLELOC_E2E_KEY")

pytestmark = pytest.mark.skipif(not (HOST and PORT and KEY), reason="no BLE-Loc server configured")


async def _wait_for(hass: HomeAssistant, predicate, timeout: float = 30.0) -> None:
    async with asyncio.timeout(timeout):
        while not predicate():
            await asyncio.sleep(0.2)
            await hass.async_block_till_done()


async def test_entities_from_real_server(hass: HomeAssistant) -> None:
    entry = MockConfigEntry(
        domain="bleloc",
        title="BLE-Loc",
        unique_id="e2e",
        data={CONF_HOST: HOST, CONF_PORT: int(PORT), CONF_API_KEY: KEY},
    )
    entry.add_to_hass(hass)
    assert await hass.config_entries.async_setup(entry.entry_id)
    await hass.async_block_till_done()
    assert entry.state is ConfigEntryState.LOADED

    # The demo house has 4 registered devices, 12 rooms and 22 nodes.
    ent_reg = er.async_get(hass)
    entities = [e for e in ent_reg.entities.values() if e.config_entry_id == entry.entry_id]
    trackers = [e for e in entities if e.domain == "device_tracker"]
    occupied = [e for e in entities if e.entity_id.endswith("_occupied")]
    online = [e for e in entities if e.entity_id.endswith("_online")]
    assert len(trackers) == 4
    assert len(occupied) == 12
    assert len(online) == 22

    # The key tag lies still in the hallway; the WebSocket keeps its room current.
    keys_room = next(e.entity_id for e in entities if e.unique_id.endswith("_device_keys-max_room"))
    await _wait_for(hass, lambda: (st := hass.states.get(keys_room)) is not None and st.state == "Flur")
    keys_tracker = next(e.entity_id for e in trackers if e.unique_id.endswith("_device_keys-max_tracker"))
    assert hass.states.get(keys_tracker).state == STATE_HOME
    attrs = hass.states.get(keys_room).attributes
    assert 0 <= attrs["x"] <= 5 and 4 <= attrs["y"] <= 6

    hallway = next(e.entity_id for e in occupied if "flur_eg" in e.unique_id)
    # Only items are in the hallway at rest, so it may be unoccupied; the state must be valid.
    assert hass.states.get(hallway).state in ("on", "off")
    assert all(hass.states.get(e.entity_id).state == STATE_ON for e in online)

    assert await hass.config_entries.async_unload(entry.entry_id)
