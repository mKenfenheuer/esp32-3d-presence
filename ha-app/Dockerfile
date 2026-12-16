# Home Assistant app image: the standalone BLE-Loc server image plus app labels.
# The server detects the app environment itself (SUPERVISOR_TOKEN and
# /data/options.json): it reads the options, serves ingress, stores its SQLite
# database in /data and registers the Supervisor discovery for the integration.
ARG BUILD_FROM
FROM ${BUILD_FROM}

ARG BUILD_ARCH
ARG BUILD_VERSION

LABEL \
    io.hass.name="BLE-Loc" \
    io.hass.description="BLE room and position tracking with ESP32 nodes" \
    io.hass.type="addon" \
    io.hass.version="${BUILD_VERSION}" \
    io.hass.arch="${BUILD_ARCH}" \
    maintainer="Max"

# The Supervisor mounts /data owned by root; the standalone image runs as a non-root user.
USER root
