@echo off
rem Double-click to remove Grid Robotics (its installed folder and the Desktop shortcut). Your settings and designs stay.
where py >nul 2>nul
if %errorlevel%==0 (py -3 "%~dp0install.py" --uninstall) else (python "%~dp0install.py" --uninstall)
pause
