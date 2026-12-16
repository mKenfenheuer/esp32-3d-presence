#!/usr/bin/env python3
"""Collect the built OTA images of all boards for the server image.

Usage (from firmware/, after `pio run`):  python tools/bundle.py <output dir>

Writes <board>.bin per environment and manifest.json with version, board,
file, size and SHA-256. The server offers these images as OTA updates to
nodes with the same board (BLELOC_BOARD) and an older version.
"""

from __future__ import annotations

import configparser
import hashlib
import json
import pathlib
import re
import shutil
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
BOARD = re.compile(r'-DBLELOC_BOARD=\\?"([^"\\]+)\\?"')


def main() -> int:
    if len(sys.argv) != 2:
        print(__doc__)
        return 2
    out = pathlib.Path(sys.argv[1])
    out.mkdir(parents=True, exist_ok=True)
    ini = configparser.ConfigParser(interpolation=None)
    ini.read(ROOT / "platformio.ini")
    version = (ROOT / "version.txt").read_text().strip()

    images = []
    for section in ini.sections():
        if not section.startswith("env:"):
            continue
        env = section[4:]
        match = BOARD.search(ini[section].get("build_flags", ""))
        binary = ROOT / ".pio" / "build" / env / "firmware.bin"
        if not match or not binary.exists():
            print(f"skip {env}: {'no BLELOC_BOARD' if not match else 'not built'}")
            continue
        board = match.group(1)
        file = f"{board}.bin"
        shutil.copyfile(binary, out / file)
        data = binary.read_bytes()
        images.append(
            {
                "board": board,
                "env": env,
                "file": file,
                "size": len(data),
                "sha256": hashlib.sha256(data).hexdigest(),
            }
        )
        print(f"{env}: {board} {len(data)} bytes")

    (out / "manifest.json").write_text(
        json.dumps({"version": version, "images": images}, indent=2) + "\n"
    )
    return 0 if images else 1


if __name__ == "__main__":
    sys.exit(main())
