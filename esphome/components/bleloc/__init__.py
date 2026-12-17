# SPDX-License-Identifier: Apache-2.0
"""BLE-Loc node as an ESPHome component.

Reports the advertisements esp32_ble_tracker receives to a BLE-Loc server, with the
same signed UDP protocol as the BLE-Loc firmware (docs/protocol.md). Without a key in
the YAML the device waits for an adoption from the BLE-Loc web UI or Home Assistant.
"""

import esphome.codegen as cg
import esphome.config_validation as cv
from esphome.const import CONF_ID, CONF_NAME, CONF_PORT
from esphome.core import CORE

from esphome import automation
from esphome.components import esp32_ble_tracker, socket, web_server_base

CODEOWNERS = ["@mKenfenheuer"]
DEPENDENCIES = ["esp32_ble_tracker", "network"]
AUTO_LOAD = ["web_server_base"]

CONF_KEY = "key"
CONF_SERVER = "server"
CONF_ADOPTION = "adoption"
CONF_ON_IDENTIFY = "on_identify"
CONF_WEB_SERVER_BASE_ID = "web_server_base_id"

DEFAULT_UDP_PORT = 47900

bleloc_ns = cg.esphome_ns.namespace("bleloc_esphome")
BleLocNode = bleloc_ns.class_(
    "BleLocNode", cg.Component, esp32_ble_tracker.ESPBTDeviceListener
)
ResetAction = bleloc_ns.class_("ResetAction", automation.Action)


def _key(value):
    value = cv.string_strict(value).strip().lower().replace(":", "").replace(" ", "")
    if len(value) != 64 or any(c not in "0123456789abcdef" for c in value):
        raise cv.Invalid("The node key has 64 hex characters, as BLE-Loc shows it")
    return value


def _server(value):
    value = cv.string_strict(value).strip()
    host, sep, port = value.rpartition(":")
    if not sep:
        host, port = value, str(DEFAULT_UDP_PORT)
    if not host:
        raise cv.Invalid(
            "Give the server as host or host:port, e.g. 192.168.1.10:47900"
        )
    try:
        port_value = int(port)
    except ValueError as err:
        raise cv.Invalid(f"Invalid port: {port}") from err
    if not 1 <= port_value <= 65535:
        raise cv.Invalid(f"Invalid port: {port}")
    if len(host) > 63:
        raise cv.Invalid("The host name is too long")
    return {"host": host, CONF_PORT: port_value}


def _consume_sockets(config):
    # One UDP socket for the link to the server, one HTTP client for the adoption.
    socket.consume_sockets(1, "bleloc", socket.SocketType.UDP)(config)
    if config[CONF_ADOPTION]:
        web_server_base.add_httpd_clients(1, "bleloc")
    return config


CONFIG_SCHEMA = cv.All(
    cv.Schema(
        {
            cv.GenerateID(): cv.declare_id(BleLocNode),
            cv.GenerateID(CONF_WEB_SERVER_BASE_ID): cv.use_id(
                web_server_base.WebServerBase
            ),
            cv.Optional(CONF_KEY): cv.All(cv.string_strict, _key),
            cv.Optional(CONF_SERVER): _server,
            cv.Optional(CONF_NAME): cv.All(cv.string_strict, cv.Length(max=32)),
            cv.Optional(CONF_ADOPTION, default=True): cv.boolean,
            cv.Optional(CONF_ON_IDENTIFY): automation.validate_automation(single=True),
        }
    )
    .extend(esp32_ble_tracker.ESP_BLE_DEVICE_SCHEMA)
    .extend(cv.COMPONENT_SCHEMA),
    cv.only_on_esp32,
    _consume_sockets,
)


async def to_code(config):
    # ESP-IDF 6 dropped the legacy mbedtls AES API; like ESPHome's own IRK resolution the
    # component uses the portable implementation, checked against docs/protocol.md vectors.
    cg.add_build_flag("-DBLELOC_PORTABLE_CRYPTO")
    var = cg.new_Pvariable(config[CONF_ID])
    await cg.register_component(var, config)
    await esp32_ble_tracker.register_ble_device(var, config)
    await cg.get_variable(config[CONF_WEB_SERVER_BASE_ID])

    if key := config.get(CONF_KEY):
        cg.add(
            var.set_fixed_key(
                [cg.RawExpression(f"0x{key[i : i + 2]}") for i in range(0, 64, 2)]
            )
        )
    if server := config.get(CONF_SERVER):
        cg.add(var.set_server(server["host"], server[CONF_PORT]))
    if name := config.get(CONF_NAME):
        cg.add(var.set_node_name(name))
    cg.add(var.set_adoption(config[CONF_ADOPTION]))
    if "web_server" in CORE.config:
        cg.add(var.set_http_port(CORE.config["web_server"].get(CONF_PORT, 80)))

    if identify := config.get(CONF_ON_IDENTIFY):
        cg.add(var.set_has_identify(True))
        await automation.build_automation(
            var.get_identify_trigger(), [(cg.uint32, "seconds")], identify
        )


@automation.register_action(
    "bleloc.reset",
    ResetAction,
    cv.Schema({cv.GenerateID(): cv.use_id(BleLocNode)}),
)
async def reset_action_to_code(config, action_id, template_arg, args):
    var = cg.new_Pvariable(action_id, template_arg)
    await cg.register_parented(var, config[CONF_ID])
    return var
