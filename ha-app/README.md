# BLE-Loc app for Home Assistant

The app runs the BLE-Loc server inside Home Assistant. ESP32 nodes send their Bluetooth measurements to it, and the server locates phones, watches and tags per room and as a position in the floor plan. The BLE-Loc integration (`custom_components/bleloc`) turns the results into Home Assistant entities.

![Supports aarch64][aarch64-shield] ![Supports amd64][amd64-shield]

**Contents of this folder**

- `config.yaml`: app definition (host network, ingress, Supervisor discovery, options).
- `build.yaml`: base image per architecture. It points to the standalone server image `ghcr.io/mkenfenheuer/bleloc-server`, which the workflow [.github/workflows/image.yml](../.github/workflows/image.yml) builds for amd64 and arm64. The Supervisor builds the small app image on top of it during installation.
- `Dockerfile`: adds the app labels to the server image. The server itself handles the app environment.
- `DOCS.md`: installation and configuration, shown in the app store.

See [DOCS.md](DOCS.md) for installation and configuration.

[aarch64-shield]: https://img.shields.io/badge/aarch64-yes-green.svg
[amd64-shield]: https://img.shields.io/badge/amd64-yes-green.svg
