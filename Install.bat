@echo off
rem From the source code: builds Grid Robotics, then installs it (needs Python 3). Players: use the release zip's Install.bat.
cd /d "%~dp0"
set PY=
where python >nul 2>nul && set PY=python
where py >nul 2>nul && set PY=py -3
if "%PY%"=="" (
  echo This is Grid Robotics's source code: building it needs Python 3 and the Space Engineers 2 Mod SDK.
  echo To play, download SE2GridRobotics-^<version^>.zip from the repository's Releases page, extract it and run its Install.bat.
  pause
  exit /b 1
)
if exist "%~dp0build.py" if not exist "%~dp0dist\SE2GridRobotics\SE2GridRobotics.dll" (
  %PY% "%~dp0build.py" || goto :fail
)
%PY% "%~dp0install.py" || goto :fail
pause
exit /b 0
:fail
echo.
echo Something went wrong - see the messages above. (Grid Robotics's installer needs Python 3: https://www.python.org/downloads/)
pause
exit /b 1
