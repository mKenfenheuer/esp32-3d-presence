#!/usr/bin/env python3
# SPDX-License-Identifier: Apache-2.0
"""Generates scenarios/demo-house.json: a two-storey house with garden, 22 nodes and five devices.

Floors share one coordinate system (metres). Walls leave 0.9 m gaps for doors.
Run: python3 scenarios/generate_demo.py
"""
import hashlib
import json
import os


def key(node_id):
    return hashlib.sha256(("bleloc-demo-" + node_id).encode()).hexdigest()


def rect(x1, y1, x2, y2):
    return [[x1, y1], [x2, y1], [x2, y2], [x1, y2]]


def wall(x1, y1, x2, y2, db=4.0):
    return {"x1": x1, "y1": y1, "x2": x2, "y2": y2, "attenuationDb": db}


def hwall(y, x1, x2, doors=(), db=4.0):
    """Horizontal wall from x1 to x2 at y with door gaps centred at the given x values."""
    out, start = [], x1
    for d in sorted(doors):
        out.append(wall(start, y, d - 0.45, y, db))
        start = d + 0.45
    out.append(wall(start, y, x2, y, db))
    return out


def vwall(x, y1, y2, doors=(), db=4.0):
    out, start = [], y1
    for d in sorted(doors):
        out.append(wall(x, start, x, d - 0.45, db))
        start = d + 0.45
    out.append(wall(x, start, x, y2, db))
    return out


stairs = {"kind": "stairs", "name": "Treppe", "polygon": rect(3.6, 4.1, 4.9, 5.9)}
terrace_door = {"kind": "passage", "name": "Terrassentür", "polygon": rect(7.5, 9.4, 9.0, 10.6)}

eg = {
    "id": "eg", "name": "EG", "level": 0, "elevation": 0, "width": 12, "depth": 10, "haFloorId": "erdgeschoss",
    "rooms": [
        {"id": "kueche", "name": "Küche", "haAreaId": "kuche", "polygon": rect(0, 0, 5, 4)},
        {"id": "wohnzimmer", "name": "Wohnzimmer", "haAreaId": "wohnzimmer", "polygon": rect(5, 0, 12, 10)},
        {"id": "flur_eg", "name": "Flur", "haAreaId": "flur", "polygon": rect(0, 4, 5, 6)},
        {"id": "bad_eg", "name": "Gäste-WC", "haAreaId": "gaste_wc", "polygon": rect(0, 6, 2.5, 10)},
        {"id": "buero", "name": "Büro", "haAreaId": "buro", "polygon": rect(2.5, 6, 5, 10)},
    ],
    "walls": (
        hwall(0, 0, 12, db=12) + hwall(10, 0, 12, doors=[8.25], db=12) + vwall(0, 0, 10, db=12) + vwall(12, 0, 10, db=12)
        + vwall(5, 0, 10, doors=[2.0, 5.0, 8.0]) + hwall(4, 0, 5, doors=[2.0]) + hwall(6, 0, 5, doors=[1.25, 3.75])
        + vwall(2.5, 6, 10)
    ),
    "zones": [stairs, terrace_door],
}

og = {
    "id": "og", "name": "OG", "level": 1, "elevation": 2.9, "width": 12, "depth": 10, "haFloorId": "obergeschoss",
    "rooms": [
        {"id": "schlafzimmer", "name": "Schlafzimmer", "haAreaId": "schlafzimmer", "polygon": rect(0, 0, 6, 4)},
        {"id": "kinderzimmer", "name": "Kinderzimmer", "haAreaId": "kinderzimmer", "polygon": rect(6, 0, 12, 4)},
        {"id": "flur_og", "name": "Flur OG", "haAreaId": "flur_og", "polygon": rect(0, 4, 12, 6)},
        {"id": "bad_og", "name": "Bad", "haAreaId": "bad", "polygon": rect(0, 6, 5, 10)},
        {"id": "arbeitszimmer", "name": "Arbeitszimmer", "haAreaId": "arbeitszimmer", "polygon": rect(5, 6, 12, 10)},
    ],
    "walls": (
        hwall(0, 0, 12, db=12) + hwall(10, 0, 12, db=12) + vwall(0, 0, 10, db=12) + vwall(12, 0, 10, db=12)
        + hwall(4, 0, 12, doors=[2.0, 9.0]) + hwall(6, 0, 12, doors=[2.0, 8.0]) + vwall(6, 0, 4) + vwall(5, 6, 10)
    ),
    "zones": [stairs],
}

garden = {
    "id": "garten", "name": "Garten", "level": 0, "elevation": 0, "width": 12, "depth": 18, "haFloorId": "garten",
    "rooms": [
        {"id": "terrasse", "name": "Terrasse", "haAreaId": "terrasse", "polygon": rect(5, 10, 12, 13)},
        {"id": "garten", "name": "Garten", "haAreaId": "garten", "polygon": rect(0, 10, 12, 18)},
    ],
    "walls": [],
    "zones": [terrace_door],
}

nodes = []


def node(n, name, floor, x, y, offset=0.0):
    node_id = "b10c%08x" % n
    nodes.append({"id": node_id, "name": name, "floor": floor, "x": x, "y": y, "z": 1.2, "key": key(node_id), "trueRxOffset": offset})


i = 1
for name, floor, x, y in [
    ("Küche Nordwest", "eg", 0.3, 0.3), ("Küche Nordost", "eg", 4.7, 0.3), ("Küche Süd", "eg", 2.5, 3.7),
    ("Wohnzimmer Nordwest", "eg", 5.3, 0.3), ("Wohnzimmer Nordost", "eg", 11.7, 0.3), ("Wohnzimmer Südost", "eg", 11.7, 9.7),
    ("Wohnzimmer Südwest", "eg", 5.3, 9.7), ("Flur EG", "eg", 0.3, 5.0), ("Gäste-WC", "eg", 1.2, 9.7), ("Büro", "eg", 4.7, 9.7),
    ("Schlafzimmer West", "og", 0.3, 0.3), ("Schlafzimmer Ost", "og", 5.7, 3.7), ("Kinderzimmer West", "og", 6.3, 0.3),
    ("Kinderzimmer Ost", "og", 11.7, 3.7), ("Flur OG West", "og", 0.3, 5.0), ("Flur OG Ost", "og", 11.7, 5.0),
    ("Bad", "og", 2.5, 9.7), ("Arbeitszimmer West", "og", 5.3, 9.7), ("Arbeitszimmer Ost", "og", 11.7, 6.3),
    ("Terrasse", "garten", 11.7, 10.3), ("Gartenhaus", "garten", 0.5, 17.5), ("Garten Ost", "garten", 11.7, 17.5),
]:
    # Real receivers differ by a few dB; the node calibration has to find these offsets.
    node(i, name, floor, x, y, offset=[0, 2, -2, 1, -1, 3, -3, 0, 1, -1][i % 10])
    i += 1

devices = [
    {
        "id": "iphone-max", "name": "iPhone Max", "kind": "person", "person": "Max", "icon": "mdi:cellphone",
        "type": "irk", "secret": "ec0234a357c8ad05341010a60a397d9b", "txRefRssi": -63, "advertIntervalMs": 300, "speed": 0.8,
        "path": [
            {"floor": "eg", "x": 2.5, "y": 2.0, "pause": 20}, {"floor": "eg", "x": 2.0, "y": 5.0},
            {"floor": "eg", "x": 5.0, "y": 5.0}, {"floor": "eg", "x": 8.5, "y": 5.0, "pause": 20},
            {"floor": "eg", "x": 5.0, "y": 5.0}, {"floor": "eg", "x": 4.2, "y": 5.0},
            {"floor": "og", "x": 4.2, "y": 5.0}, {"floor": "og", "x": 2.0, "y": 5.0}, {"floor": "og", "x": 2.0, "y": 2.0, "pause": 20},
            {"floor": "og", "x": 2.0, "y": 5.0}, {"floor": "og", "x": 4.2, "y": 5.0}, {"floor": "eg", "x": 4.2, "y": 5.0},
            {"floor": "eg", "x": 2.0, "y": 5.0},
        ],
    },
    {
        "id": "watch-anna", "name": "Watch Anna", "kind": "person", "person": "Anna", "icon": "mdi:watch",
        "type": "ibeacon", "secret": "e2c56db5-dffb-48d2-b060-d0f5a71096e0-1-7", "txRefRssi": -66, "advertIntervalMs": 200, "speed": 0.6,
        "path": [
            {"floor": "og", "x": 9.0, "y": 2.0, "pause": 30}, {"floor": "og", "x": 9.0, "y": 5.0},
            {"floor": "og", "x": 8.5, "y": 8.0, "pause": 30}, {"floor": "og", "x": 9.0, "y": 5.0},
        ],
    },
    {
        "id": "keys-max", "name": "Schlüssel Max", "kind": "item", "icon": "mdi:key",
        "type": "mac", "secret": "c41a2b3c4d5e", "txRefRssi": -60, "advertIntervalMs": 100, "speed": 1.0,
        "path": [{"floor": "eg", "x": 1.0, "y": 5.5}],
    },
    {
        "id": "airtag-backpack", "name": "Rucksack", "kind": "item", "icon": "mdi:bag-personal",
        "type": "findmy", "secret": "d2a1b3c4e5f6", "txRefRssi": -62, "advertIntervalMs": 2000, "speed": 0.7, "rotateAddressSeconds": 120,
        "path": [
            {"floor": "eg", "x": 3.5, "y": 8.0, "pause": 60}, {"floor": "eg", "x": 3.75, "y": 6.5}, {"floor": "eg", "x": 6.0, "y": 5.0},
            {"floor": "eg", "x": 8.25, "y": 9.0}, {"floor": "garten", "x": 8.25, "y": 11.0}, {"floor": "garten", "x": 6.0, "y": 15.0, "pause": 60},
            {"floor": "garten", "x": 8.25, "y": 11.0}, {"floor": "eg", "x": 8.25, "y": 9.0}, {"floor": "eg", "x": 6.0, "y": 5.0},
            {"floor": "eg", "x": 3.75, "y": 6.5},
        ],
    },
    {
        "id": "guest-phone", "name": "Unbekanntes Telefon", "kind": "person", "icon": "mdi:cellphone",
        "type": "mac", "secret": "f0e1d2c3b4a5", "txRefRssi": -65, "advertIntervalMs": 500, "register": False,
        "path": [{"floor": "eg", "x": 9.0, "y": 3.0}],
    },
]

scenario = {
    "floors": [eg, og, garden],
    "nodes": nodes,
    "devices": devices,
    "radio": {"exponent": 2.7, "noiseSigmaDb": 4, "floorAttenuationDb": 15, "dropRate": 0.1, "minRssi": -100, "carryHeight": 1.0, "seed": 42},
}

out = os.path.join(os.path.dirname(os.path.abspath(__file__)), "demo-house.json")
with open(out, "w", encoding="utf-8") as f:
    json.dump(scenario, f, ensure_ascii=False, indent=2)
print(f"wrote {out}: {len(nodes)} nodes, {len(devices)} devices")
