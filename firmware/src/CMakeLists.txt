# SPDX-License-Identifier: Apache-2.0
# PlatformIO compiles the sources; this file only declares the component and
# its ESP-IDF dependencies for the CMake configuration step.
FILE(GLOB_RECURSE app_sources ${CMAKE_SOURCE_DIR}/src/*.*)
idf_component_register(
    SRCS ${app_sources}
    REQUIRES nvs_flash esp_wifi esp_netif esp_event esp_eth esp_timer esp_http_server
             esp_https_ota esp_http_client app_update esp_partition mbedtls bt lwip driver
             esp_driver_gpio)
