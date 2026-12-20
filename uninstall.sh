#!/bin/sh
# Removes Grid Robotics on Linux (the installed mod folder and the launcher). Needs Python 3.
cd "$(dirname "$0")"
python3 install.py --uninstall
