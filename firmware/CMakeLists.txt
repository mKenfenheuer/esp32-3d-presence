# SPDX-License-Identifier: Apache-2.0
cmake_minimum_required(VERSION 3.16)
# The firmware version comes from version.txt (also used by esp_app_get_description()).
include($ENV{IDF_PATH}/tools/cmake/project.cmake)
project(bleloc-node)
