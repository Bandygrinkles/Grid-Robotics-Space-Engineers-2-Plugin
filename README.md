# Grid Robotics, Orbital API + Mech Creator API

A code plugin for **Space Engineers 2** (`SE2GridRobotics.dll`). It loads through the game's own `-plugins:` launch
option or the SE2 Prototype Hub.

## Before you run it

This is a prototype plugin, not part of the game. A plugin is code that runs inside Space Engineers 2 with the same
access to your PC as any program you start, and it is not signed or checked by anyone. Only run it if you trust where
you got it from, and back up any save you care about first.

## What it does

- **Mech Creator (grid NPCs):** build a mech out of blocks (limbs on hinges or rotors), name its main grid
  `NPC: <name>`, and it becomes a design (saved in `%APPDATA%\SpaceEngineers2\GridRobotics\npcs`). Any shape walks: up
  to 4 legs a side (grids named `Left Leg 1`-`4` / `Right Leg 1`-`4` keep that order), one arm a side or none, guns on
  the torso and legs. You can drive your own from its cockpit.
- **Mecha Brain:** a 0.5 m block (Automation > Mecha Brain). A mech with a working one walks, aims and fires as one of
  the game's own NPCs, follows you and takes the Command Pad's orders. Without one it stands by: only a pilot moves it.
- **Mecha Relay:** the game's Sensor (Automation > Mecha Relay) with a Program and a State menu in its control panel.
  While it detects something, its grid (a mech, robot or regular grid) runs that saved program and plays that custom
  state.
- **Signal Jammer:** the game's small antenna (Automation > Signal Jammer). Name hostile grids on it
  (`Signal Jammer: Pirate Frigate, Raider 2`); while it is within one of their antennas' range, that antenna is switched
  off (only antennas, only on those grids) and switched back on once no jammer holds it.
- **Grenade Launcher Turret and Mine Layer:** both fire the game's frag grenades. The turret (a rocket turret with a
  rotary grenade launcher head) throws them far in an aimed arc; their fuse starts when they hit something (or after
  120 s). The Mine Layer (a 2.5 m fixed weapon) drops clusters of mines that settle on the ground or float in space, and
  go off when another grid or a character touches them, never from the ship that dropped them.
- **Energy Blade:** an emitter block with a 10 m blade of ion flame that cuts other grids' blocks while it's on. Mechs
  swing it: give the Swing1 to Swing4 states clips, or let the arm swing by itself.
- **Energy Shield:** a half-size Gravity Generator whose Distance Reach sets a bubble that keeps out rounds, shots, other
  grids, loose objects and NPCs (players pass), and keeps its ship off the ground.
- **Guided Rocket Launcher:** the game's rocket launcher; hold Ctrl and its rockets in flight steer onto your crosshair.
- **Parking and flying mechs:** press the parking brake key (P) in one of your mechs' cockpits, or P on foot looking at
  it, and it stays where it is (still aiming and firing) until you press it again. A mech with thrusters that lift its
  weight flies: Space/C/WASD at its controls, and on its own it flies to keep up with you or (hostile) up to its target.
  It leans into its flight about its torso and its legs swing and trail as it moves.
- **NPC Spawner block:** a timer block (build menu: Automation) that spawns NPCs on top of itself each time it fires.
  Its name says which: `NPC Spawner: 2x Rifleman, My Mech`; add `ally` for allies.
  Add `weapon: <name>` to arm them with any hand weapon, the game's or a mod's (`weapon: A / B` one of those each,
  `weapon: random` any); the names are listed in `%APPDATA%\SpaceEngineers2\GridRobotics\npc weapons.txt`.
- **Hostile ships from your blueprints:** name an NPC Spawner after one of your saved blueprints (`NPC Spawner: My
  Fighter`, or `NPC Spawner: Ship: My Fighter`). Each time it fires, that ship comes in, hostile, on a path past the
  spawner from 2 km out. It needs a cockpit, thrusters and weapons. It holds its height over a planet and climbs over
  terrain; within its weapons' reach it circles above you (planet) or round you (space), nose on you, its fixed guns
  firing when they bear and its turrets by themselves. Out of reach for 15 s it goes on its way; after 8 km without
  meeting you it's removed. Shooting out its cockpit or every thruster leaves a wreck.
- **The Future Tech module:** extra turret features for the Future Tech: Weapons & Tools mod, under one switch (it
  works without them):
  - **Artillery arcs:** the Plasma Artillery's, Cruiser's, Battleship's and Super-Heavy's shells fall under gravity on
    a curve (any mod's shells marked for it too). Their turrets aim high enough for the curve and lead moving targets.
    At their controls a shot lands on what the crosshair is on; aim at the sky to lob it over a hill. A shell flies
    straight for the first half of its range, then falls; in gravity it flies until it hits something (20 km at most,
    past its listed range); in space it flies straight, as before.
  - **Indirect fire:** those turrets also fire at ships and bases they can't see straight, lobbing their shells over
    hills when a curve within the gun's tilt reaches them.
  - **Light menus on moving parts:** a turret's (any block's) light menu also colours the glow on its turning and
    spinning parts, which the game itself never does (the parts its light swap names: Future Tech's turrets list theirs).
  - **Camera hotbar:** Future Tech's Camera Turret and Pilot Camera show the ship's hotbar in their view (the game hides
    it at every turret's controls).
- **Elbow Joints:** 2.5 m and 0.5 m (Mechanical > Elbow Joints): a rotor whose turntable carries a hinge, so the top spins
  and bends, each joint with its own controls. Place one block; the plugin adds the hinge as the turntable is built
  (without it, place an Elbow Hinge on the turntable).
- **Orbital API:** name any antenna of yours `Orbital Relay`. Put turrets on its ship in block groups named
  `Salvo Group 1`, `2` and `3`: any turret, the game's or a mod's. Make beacons at a Gearforge (Consumables), put one
  on your hotbar and use it to throw it:
  - **Salvo Beacon 1/2/3:** that group's turrets fire at the area round the beacon for 3 s.
  - **Planet Buster Beacon:** every turret in the Salvo Groups fires everything it holds.
  - **Teleport Beacon:** stand still for 5 s and you're teleported onto a **Teleporter** on a relay ship. Move, and it
    blows up on you.
  - **Turret Warp Beacon:** a turret built on a **Turret Teleporter** on a relay ship warps to the beacon, fights for
    60 s, then warps back.
  - **Grid Warp Remote** (a hand tool, not a beacon): place a **Grid Warper** (0.5 m, Automation > Grid Warp) on a ship
    or a grid mech, and make the remote and its **Grid Warp Charges** at a Gearforge (Grid Robotics tab). Right click
    picks one of your grids with a Grid Warper and says whether your relays reach it; R lists them all. Left click uses
    a charge: that grid, with every grid joined to it, warps in where you look (within 300 m), the warper's top facing
    up, clear of the ground. A powered-on grid mech instead stands up there. The grid must be inside the range of any
    relay linked to the one you're in (it needs no relay of its own). Grid Warp Beacons made before still work.

  - **Grid Remote** (a hand tool): put a **Remote Control** block (0.5 m, Automation > Remote Control), an antenna and
    a cockpit or control seat on a grid, and the remote pilots it from anywhere your relays reach. Right click picks
    the grid, R lists them, left click puts you at its seat: its controls, toolbar and camera are exactly a pilot's. F
    leaves the seat and puts you back where you stood. Passenger seats are passed over (they can't fly a grid).
  - **Ore through the relays:** every working ore detector on a ship linked to your relays keeps searching, and its finds
    show on your HUD as ore markers marked `(relay)`, wherever you are in the network.

  Relays chain: two `Orbital Relay` antennas are linked when either one's range reaches the other. Stand in range of any
  relay and your calls reach every ship whose relay links to it, however far. Turrets keep their own range; a salvo
  reaches as far as the relays do (rounds past their range are fired again near their point). Salvos hit you too: throw far.

- **Shot camera:** fire any weapon with Ctrl held and your view follows that round to where it lands, turning with the
  mouse so you can look round it in flight. Ctrl again ends it.
- **Tank Treads:** 1.25 m track pieces (Mechanical) whose links run round their road wheels as the vehicle moves; put a
  row of them under a vehicle and A/D turn it on the spot. Pieces set apart or stepped up still make one track, and the
  armoured skirt plates lie along its top run.
- **Gravity Waves (built in):** the Gravity Wave Gun and the Tractor Beam Turret, made at the Gearforge in their
  own **Gravity Waves** tab. No `-loadScripts` needed.
  - **Gun:** left click grabs a loose grid within 40 m (70 t in 1 g, up to 2,200 t in zero g). Hold right click to
    steer: W/S push and pull, A/D turn, Q/E roll. **Hold Shift to turn it any way with the mouse** (your view stays).
  - **Turret:** grabs grids up to 150 m away and 25,000 t, and keeps holding when you leave its controls. At its
    controls, **hold right click to turn what it holds with the mouse**, and **Shift + W/S** to move it nearer or
    farther.
  - Copied from the Tractor Beams & Gravity Waves Workshop mod with ids of its own: running both gives two of each.

Details: [docs/FEATURES.md](docs/FEATURES.md). Single player only.

## Turning features on and off

`%APPDATA%\SpaceEngineers2\GridRobotics\features.ini` (written the first time the plugin runs) has one line per
feature: `grid_npcs`, `orbital_api`, `gravity_waves`, `hostile_ships`, `elbow_joints`, then the Future Tech
module in one section: `future_tech` (off: all of it), `light_menus`, `camera_hotbar`, `artillery_arcs`, `indirect_fire`.
Each is `on` or `off`. Restart the game after a change. `debug_log` (off by default) has the plugin write what it does
to `gridrobotics.log` and the game's log; off, only its errors are written.
A feature that's off does nothing, but its blocks and items still load, so worlds that use them still open.

## Install (players)

You need Space Engineers 2 on Steam (Windows), the build the plugin was made for or newer, and
[Python 3](https://www.python.org/downloads/).

1. Download `SE2GridRobotics-<version>.zip` from this repository's **Releases** page (not *Code > Download ZIP*: that
   is the source code).
2. Extract it anywhere.
3. Double-click **`Install.bat`** (it runs `install.py`; or run `python install.py` yourself). It copies the plugin to
   `%LOCALAPPDATA%\SE2GridRobotics\Mod` (nothing is written into the game's own folder) and puts a
   **Grid Robotics SE2 Prototype** shortcut on your Desktop.
4. Double-click **Grid Robotics SE2 Prototype**: Steam starts your own copy of Space Engineers 2 with the plugin. Load or start
   a world.

Rather start from your Steam library? Set the launch option the installer shows (it copies it to the clipboard) in
Space Engineers 2 > Properties > Launch Options:

```
"-plugins:C:\Users\<you>\AppData\Local\SE2GridRobotics\Mod\SE2GridRobotics.dll"
```

Uninstall: `Uninstall.bat` (your settings and mech designs in `%APPDATA%\SpaceEngineers2\GridRobotics` stay).

Linux (Steam's Proton): start the game once through Steam, then run `./install.sh` from the extracted folder (needs
Python 3). It adds a *Grid Robotics SE2 Prototype* launcher.

If nothing happens in game, see `%APPDATA%\SpaceEngineers2\Temp\Logs` for "Plugin NOT loaded", and check that the game
build is at least the one in `built-for.txt`.

## Keys

Driving a mech (sit in its cockpit):

| Key | Use |
|---|---|
| W, A, S, D | Walk (Shift runs) |
| Mouse / left mouse | Aim / fire its guns picked on the hotbar |
| Space | Lift off, if its thrusters carry it |
| P | Park it |
| Shift + mouse | Turn what the Gravity Wave Gun holds |
| Right click + mouse | Turn what a Tractor Beam Turret holds (at its controls) |
| Shift + W/S | Move what a Tractor Beam Turret holds nearer or farther (at its controls) |
| Ctrl + fire | The shot camera follows the round you fire (Ctrl again ends it) |
| Grid Remote: right click, R, left click | Pick a grid, list them, take its seat from afar (F leaves it and brings you back) |

The animation editor (terminal > Robotics > Grid Rigging) has many more: every one is listed and explained in game in
terminal > Robotics > Info > **Hotkeys**, and the ones that can be changed are changed in the **Hotkeys** tab. In GK, R +
the mouse turns the held part any way round. Toggles: **Key while playing** (off: dragging while the clip plays moves
the part for the moment only), **Smoothing** with its strength slider, 0.2 to 10x, and **Smooth clip** (on: keys set by a play-time drag are evened out; Smooth clip evens out the whole clip),
**Sub-Key** on the top bar (play-time drags become sub-keys on the keys they pass) and **Subs only** beside Play (the
clip holds still and only the sub-keys' movements play). Holding a part, right click keeps a key, Alt + right click a
sub-key. The time bars are cut into sections with tabs along the top: click one to close or open it. The Blueprints
list imports any blueprint you saved in the game as a design: its grids on hinges, rotors and pistons are its posable
parts, and grids no joint reaches (a rig docked in a hangar, a crate on a landing gear) ride along as docked parts.

## Logs and settings

- Log: `%APPDATA%\SpaceEngineers2\GridRobotics\gridrobotics.log`
- Optional `tuning.ini` in the same folder (`key=value`), e.g. `orbital_round_gap_s=0.25`, `grid_npc_cap=2`,
  `artillery_gravity=5` (how many times gravity's pull shells fall with), `artillery_straight_fraction=0.5` (of a shell's range flown straight
  before it falls), `artillery_reach_m=20000`, `grid_npc_fly_speed=30`, `grid_npc_flight=off`, `rig_max_blocks=250000`
  (the most blocks the editor projects, builds in GK or reads from a game blueprint).
- Game log: `%APPDATA%\SpaceEngineers2\Temp\Logs`

## Known limits

- Built against one Space Engineers 2 build. A game update can break it.
- The game shows a notice on exit that a Harmony plugin was loaded. That is normal.

## Build from source

Needs Space Engineers 2 (Steam) and Python 3. The Mod SDK (free Steam tool) is needed for the game content, and the
models listed under *Not in this repository* must be made first (Blender). Players don't need any of this: they use the
release zip.

```sh
python build.py      # dist/SE2GridRobotics (with Install.bat) and the release zip
python install.py    # installs your build (or Install.bat in dist/SE2GridRobotics)
```

The plugin compiles against the game's own DLLs with the game's own C# compiler (`tools/Compiler`), so no .NET SDK
is needed. Pass `--game2 "<...>/SpaceEngineers2/Game2"` or set `SE2_GAME2` (and `SE2_MODSDK`) if they aren't found.

With the .NET SDK, `dotnet build src/GridRobotics/GridRobotics.csproj -c Release` builds the plugin DLLs alone (no game
content): `src/ScriptProjects` builds the bundled script assemblies with the game's source generators, and the design
sheets' data (`src/GridRobotics/Generated/Sheets.g.cs`) is in the repository, written again by `build.py`.

| Path | What |
|---|---|
| `design/sheets` | Orbitals, beacons, NPC types and sounds as data. `tools/sheets.py` checks them and generates `Sheets.g.cs`. |
| `src/GridRobotics` | The plugin. `Plugin.cs` holds the entry point and tick hooks; `Game/` holds the features, `FutureTech/` the Future Tech module. |
| `sdkmod/GridRobotics` | The game content (Mod SDK project), written by the scripts in `tools/`. |
| `src/GravityWaves`, `src/HostileShips` | Scripts compiled as the game compiles mod scripts (`tools/script_build.py`): the Gravity Waves Workshop mod's, copied by `tools/sync_script_mods.py` (with the plugin's own changes in `tools/gravity_patches.py`), and the hostile ships' motion. |
| `lib` | Harmony 2.4.2 (MIT). |

## Not in this repository

The models, textures, icons and collision shapes that the tools make from Space Engineers 2's own assets are left out.
Make them from your own copy of the game, with the Mod SDK and Blender, before `python build.py`:

| `sdkmod/GridRobotics/Assets/...` | Made by |
|---|---|
| `BeaconThrowables` | `tools/orbitals/paint_beacon_flash.py` (Blender), then `make_beacon_throwables.py` |
| `CommandPad`, `WarpRemote`, `GridRemote`, `TeleportPad` | `tools/commandpad/forge_command_pad.py` (Blender; `--warp` for the warp remote, `--remote` for the Grid Remote, `--teleport` for the Teleport Pad), then `make_command_pad.py` |
| `ElbowJoint` | `tools/elbow/forge_elbow.py` (Blender), then `make_elbow.py` |
| `MechaBrain` | `tools/mechabrain/forge_mecha_brain.py` (Blender), then `make_mecha_brain.py` |
| `Puppet` | `tools/robot/forge_puppet.py` (Blender) |
| `GravityWaveGun`, `TractorTurret`, `ShipGravityGun` | `tools/gravitywaves/make_models.py` (Blender: the Gravity Waves mod's own tools, then copied in) |

Each script's first lines show its full command.

## Credits and licences

- This repository's own files: MIT, see [LICENSE](LICENSE).
- [Harmony](https://github.com/pardeike/Harmony) by Andreas Pardeike, MIT: see [THIRD-PARTY.txt](THIRD-PARTY.txt).
- Space Engineers is a trademark of Keen Software House. This plugin is not affiliated with or endorsed by it.
- Built with the help of an AI coding assistant (Claude).
