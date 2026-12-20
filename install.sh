#!/bin/sh
# Installs Grid Robotics on Linux (Space Engineers 2 through Steam's Proton); builds it first when run from the source
# repository. Start the game once through Steam before installing, so its Proton prefix exists. Needs Python 3.
set -e
cd "$(dirname "$0")"
if [ -f build.py ] && [ ! -f dist/SE2GridRobotics/SE2GridRobotics.dll ]; then python3 build.py; fi
python3 install.py "$@"
