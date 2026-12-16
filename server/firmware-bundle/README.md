# Bundled node firmware

CI fills this folder with one OTA image per board and `manifest.json`
(`python firmware/tools/bundle.py server/firmware-bundle` after `pio run`).
The server image copies it to `/app/firmware/`, and the server offers the
images as updates to nodes with the same board and an older version.

For a local image: build the firmware, run the script, then `docker build`.
