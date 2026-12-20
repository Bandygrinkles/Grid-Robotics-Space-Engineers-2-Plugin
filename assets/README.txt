GRID ROBOTICS, ORBITAL API + MECH CREATOR API, version {version}
A code plugin for Space Engineers 2 (SE2GridRobotics.dll).

BEFORE YOU RUN IT
  This is a prototype plugin, not part of the game. A plugin is code that runs inside Space Engineers 2 with the same
  access to your PC as any program you start, and it is not signed or checked by anyone. Only run it if you trust
  where you got it from, and back up any save you care about first.

INSTALL (needs Python 3: https://www.python.org/downloads/)
  1. Double-click Install.bat (or run: python install.py). It copies this folder's plugin to
     %LOCALAPPDATA%\SE2GridRobotics\Mod and puts a "Grid Robotics SE2 Prototype" shortcut on your Desktop.
  2. Double-click "Grid Robotics SE2 Prototype": Steam starts your own copy of the game with the plugin.
  Or set the Steam launch option the installer shows (Properties > Launch Options). It needs the game build in
  built-for.txt or newer.
  Linux (Proton): start the game once through Steam, then run ./install.sh.
  Keep the SdkMods folder beside the DLL. Uninstall: Uninstall.bat (Linux: ./uninstall.sh).

HOW TO PLAY (single player)
- Mechs: build a humanoid of blocks (limbs on hinges or rotors) and name its main grid "NPC: <name>". It becomes a
  design and stands up in front of you. Sit in its cockpit to drive one of yours (left mouse fires, Shift runs).
- NPC Spawner (build menu: Automation): each time its timer fires, NPCs stand up on top of it. Its name says which:
  "NPC Spawner: 2x Rifleman, My Mech"; "Rifleman | My Mech" picks one at random; add "ally" for allies.
- Hostile ships: name an NPC Spawner after one of your saved blueprints ("NPC Spawner: My Fighter"); each time it
  fires, that ship flies in from 2 km, hostile (it needs a cockpit, thrusters and weapons), and attacks within its
  weapons' reach. Unengaged for 8 km, it's removed.
- Orbitals: name any antenna of yours "Orbital Relay" (switched on, powered). Put turrets on its ship in block
  groups named "Salvo Group 1", "Salvo Group 2" and "Salvo Group 3" (any turret). Make Salvo Beacons 1-3 and the
  Planet Buster Beacon at a Gearforge (Consumables) and use one from the hotbar to throw it: that group's turrets fire
  at the area where it lands (the Planet Buster: every group, everything they hold). Turrets keep their own range; a
  salvo reaches as far as the relay's antenna. Throw it well away from yourself.
- Gravity Waves: make the Gravity Wave Gun and the Tractor Beam Turret at a Gearforge (Gravity Waves tab). Gun:
  left click grabs, right click steers (W/S, A/D, Q/E), Shift + mouse turns it any way. Turret: at its controls,
  right click + mouse turns what it holds, Shift + W/S moves it nearer or farther.

Features on or off: features.ini in the folder below (grid_npcs, orbital_api, gravity_waves, hostile_ships, elbow_joints and more = on/off;
restart the game after a change).

Log: %APPDATA%\SpaceEngineers2\GridRobotics\gridrobotics.log
Optional tuning: tuning.ini in the same folder (key=value), e.g. orbital_round_gap_s=0.25

Bundled library: Harmony (MIT), see THIRD-PARTY.txt. Space Engineers is a trademark of Keen Software House; this
plugin is not affiliated with or endorsed by it.
