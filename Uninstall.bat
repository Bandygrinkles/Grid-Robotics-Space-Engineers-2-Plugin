@echo off
rem Double-click to remove Grid Robotics (the installed mod folder and the Desktop shortcut). Needs Python 3.
cd /d "%~dp0"
set PY=python
where py >nul 2>nul && set PY=py -3
%PY% "%~dp0install.py" --uninstall
pause
