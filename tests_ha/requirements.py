"""Print the pip requirements the tests need beyond pytest-homeassistant-custom-component.

HA installs integration requirements at runtime, the test harness does not:
collect them from the manifests of bleloc and the Bluetooth integrations it
pulls in, so the versions match the installed Home Assistant.
"""

import json
import pathlib

import homeassistant.components as components

ROOT = pathlib.Path(__file__).resolve().parent.parent
HA = pathlib.Path(components.__file__).parent
MANIFESTS = [ROOT / "custom_components/bleloc/manifest.json"] + [
    HA / name / "manifest.json"
    for name in ("bluetooth", "bluetooth_adapters", "usb", "network", "frontend")
]

seen: list[str] = []
for manifest in MANIFESTS:
    for requirement in json.loads(manifest.read_text()).get("requirements", []):
        if requirement not in seen:
            seen.append(requirement)
print("\n".join(seen))
