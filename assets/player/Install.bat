@echo off
rem Double-click to install Grid Robotics for Space Engineers 2 (Steam). Needs Python 3 (python.org).
rem A plugin is code with full access to your PC: only run it if you trust where you got it from.
where py >nul 2>nul
if %errorlevel%==0 (py -3 "%~dp0install.py" %*) else (python "%~dp0install.py" %*)
if errorlevel 1 (
  echo.
  echo Something went wrong - see the messages above. Python 3 is needed: https://www.python.org/downloads/
)
pause
