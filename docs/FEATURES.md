# What the mod does

Everything Grid Robotics adds, how it works, and where its numbers are set.
Numbers come from the design sheets in `design/sheets` (change them there, then run `python build.py`). `projectiles.json`
(section 7) holds the orbital beacons.

The rule throughout: wherever Space Engineers 2 has a system of its own, Grid Robotics uses it. NPCs and their AI, the
turret and its targeting, explosions, damage and bodies of the dead are all the game's own; the
mod decides what arrives and when.

## 1. Calling in help: beacons

- **Orbital Relay:** the calls go through one. Name **any antenna** of yours `Orbital Relay` (a name starting so works
  too, `Orbital Relay 2`): the game's or a mod's, switched on, powered and whole. Within its broadcast range (the range
  the game itself gives that antenna, so a mod that changes antenna ranges changes the relay's too) the calls' beacons can
  be thrown; away from it, using one keeps it and the game's HUD says why instead (none built, not yours, switched off or
  unpowered, out of range: how far). The HUD also says when a relay comes into range (with its Salvo Groups' turrets)
  and when it is lost (and why). Calls already thrown still arrive. `orbital_relay=off` in tuning.ini lifts the need
  (for testing; the salvos are then plain game explosions).
- **Salvo Groups answer:** on the relay's ship (the grid it stands on), put turrets in block groups named
  `Salvo Group 1`, `Salvo Group 2` and `Salvo Group 3` (anything after the number is fine: `Salvo Group 2 (rails)`;
  subgroups count). Any turret works, the game's or a mod's.
  - **Salvo 1, 2, 3:** every turret in that group fires at random points within 12 m of the beacon for **3 s** once on
    target.
  - **Planet Buster:** every turret in Salvo Groups 1-3 fires **everything it holds** over 15 m (at most 2 minutes;
    15 s with unlimited ammo).

  A turret fires if it is working, holds ammo, can tip far enough to aim there and its line of fire is clear for its
  first 200 m. It is taken from its own targeting (nobody is put at its controls), fires its own weapon, then goes back.
  **Range:** turrets keep their own range; a round whose point is past it is fired again from 250 m short of its point,
  as the same round, so a salvo reaches as far as the relay's antenna. Explosive rounds land one at a time, at least
  0.25 s apart (`orbital_round_gap_s`). The HUD says how many turrets fire, or why some can't.
- **Beacon items:** every call has a beacon item of its own (the table below), made at the **Gearforge**, among its
  **Consumables**, for what the game's assault rifle magazine costs (1 lead ore, 1 steel plate, 1 copper ore and
  1 magnesium ore, 1.5 s each). They are consumables like the game's Medikit: they go in your consumables inventory
  (the game's own, beside your main one: 5 slots and 25 kg, shared with medikits, fuel tanks, oxygen and batteries; the
  beacons stack, 1 kg each), and the game puts one on your hotbar when you pick it up (or drag it there from the
  toolbar screen: **Character Gear**, **Consumables**). There is no menu, no code and no hotkey of the mod's: select a
  beacon on the hotbar and use it as you use a Medikit, and its **beacon** is thrown where you're looking and one is
  used up. With none left the game's own hint says so; a call that can't be made (no relay in range, or no turret in
  its Salvo Group) isn't: the beacon stays in your inventory and the HUD says why.
- **The beacon:** it leaves your hand towards whatever the crosshair is on, in first or third person (in a seat,
  from the camera). It is a real
  block: a 0.5 m dark metal cube with a small light set into each face in a chrome bezel (the game's Interior Light
  with the mod's cube model). Its light is as bright and reaches as far as the game's small Spotlight's (brightness
  400, eight times the Interior Light's reach), shining all round in the call's colour (a point light: the cube lands
  on any face), and its face lights glow 1.5 times that brightness (from afar the whole cube glows). It flies, bounces and tumbles on the game's physics like anything else thrown, and
  lands on a face. Once it comes to rest the call-in delay
  starts, and the call arrives where it lies. **On the ground it rises onto the sand:** the game draws its terrain's
  detail up to 0.2 m above or below the ground's physical surface within 30 to 40 m of the camera (its tessellation:
  offset -0.2 m, range 0.4 m), and the physics lies on the physical surface, so a beacon at rest looked half sunk in the
  ripples. At rest on terrain it is fixed where it lies (the game's own switch of a grid to a station) and rises 0.18 m
  in under half a second, onto the ripples' crests as the game draws them (`beacon_ground_lift_m` in tuning.ini; on a
  ship's deck it stays as it lies). The call itself arrives at the ground where it came to rest. Landing can't break it: it carries the game's own impact safe speed (the
  one that keeps a car's wheels whole), so nothing it hits under 50 m/s counts towards breaking it, nor does it
  break what it hits. A fall of over 120 m still can, and so can enemy fire (it has three times the light's health
  against shots and explosions); a damaged beacon still marks the spot, but one broken apart loses the call.
- **Cooldowns:** each call has its own cooldown before another of its beacons can be thrown: the game's own
  consumable cooldown, shown on the beacon's hotbar tile (the other calls' beacons can be thrown meanwhile).
- **Sounds:** the game's own warhead-arm beep as a beacon leaves your hand.
- **Notices:** everything the mod tells you (the relay coming into range or lost, a call that can't be made, the
  salvos answering, grid NPC news) pops up on the game's own HUD, where its own warnings
  do, with its icons: the antenna for the relay, its warning sign or cross for what went wrong.
  - The game shows a notice on one line and cuts a longer one off with "...", so every notice is short enough to be
    read whole, and the details (the grid, the ship, kilograms) go to `gridrobotics.log`.
  - Something with two parts (what happened, then what to do) shows as two notices, one under the other, and a long
    grid or ship name is shortened with "…". A notice that would still be too long is split the same way rather than
    cut off (`Game/Hud.cs` measures each one against the line, about 50 letters).
- **Sheet:** `orbitals.json` (name, item, delay, cooldown, beacon colour, radius, shots). Items:
  `tools/orbitals/make_orbital_items.py` (their icons: `tools/orbitals/render_beacon_icons.py`, the beacon cube lit in
  each call's colour).

| Call | Beacon item (its colour) | Delay | Cooldown | What it does |
|---|---|---|---|---|
| Salvo 1 | Salvo Beacon 1 (red) | 3 s | 20 s | Salvo Group 1 fires at the area for 3 s |
| Salvo 2 | Salvo Beacon 2 (yellow) | 3 s | 20 s | Salvo Group 2 fires at the area for 3 s |
| Salvo 3 | Salvo Beacon 3 (green) | 3 s | 20 s | Salvo Group 3 fires at the area for 3 s |
| Planet Buster | Planet Buster Beacon (orange) | 5 s | 90 s | Every turret in Salvo Groups 1-3 fires everything it holds over 15 m |

Salvos hurt anything near the beacon, including you near the beacon, including you. Throw it well away from yourself.

## 2. NPCs: who they are

- **Where they come from:** NPC Spawner blocks (section 5). There are no waves: you decide when, where and how many.
- **Who:** NPC characters spawned through the game's NPC framework: SE2's own renegade **riflemen** and NPCs
  you build yourself (section 4). The game runs everything they do: navigation, spotting you,
  approaching, taking cover, aiming and shooting, taking damage and dying. The bodies of the dead are left to the game.
- **Weapons per type:** each type in `humanoids.json` names its own weapon. For now every type uses the game's
  iron-sight **assault rifle** as a placeholder; give another row a different weapon id to arm it differently.
- **Factions:** riflemen (renegades) and grid NPCs (machines) are enemies of each other as well as of you; allies (an NPC
  Spawner named `ally ...`) fight for you.
- **Grid NPCs:** each is a whole player-built grid, tens of thousands of PCU; too many at once and the game's own PCU
  cleanup takes them apart, so at most 2 hostile grid NPCs are up at once (`grid_npc_cap` in `tuning.ini`).
- **Sheet:** `humanoids.json` (character prefab, behaviour, weapon, faction).

## 3. The mod's game content

- **What it is:** a small Space Engineers 2 Mod SDK project (`sdkmod/GridRobotics`): the grid NPCs' invisible **puppet**
  (section 4), the orbital **beacon** cube and the calls' **beacon items** (section 1), the **NPC Spawner** block
  (section 5). The plugin makes every
  world load it.
- **Building it:** `tools/robot/make_puppet_mod.py`, `tools/beacon/make_beacon_mod.py`,
  `tools/orbitals/make_orbital_items.py` and `tools/spawner/make_spawner_mod.py` write it; `build.py` builds it with the
  SDK's own content builder (`tools/robot/build_robot_mod.py`, with the `tools/SdkBuild` startup hook) when the Mod SDK
  is installed.

## 4. NPCs you build yourself (the Mech Creator)

- **How:** build a humanoid out of blocks, with its limbs on hinges or rotors (each limb a subgrid). Name each subgrid
  for what it is: `Head`, `Left Arm`, `Right Arm`, `Left Leg`, `Right Leg` (also Hand, Foot, Shoulder, Thigh, ...; any
  wording with left/right). Only the first segment of a limb needs a name: an unnamed subgrid continues the limb it
  hangs from (forearm after upper arm, shin after thigh). Then name the main grid `NPC: <name>`, for example
  `NPC: Sentry Bot`.
- **What happens:** within a second the mod records the whole assembly as a design
  (`%APPDATA%\SpaceEngineers2\GridRobotics\npcs\<name>.json`), removes the grids from the world and stands one up in front of you
  as your ally: armed, an enemy of every hostile faction and friendly to you, it follows you around, each ally in its own place fanned out behind you (walking, or running when it has
  fallen far behind); more than 15 m from its place it keeps up even in a fight (its guns fire as it walks). Pasting the same `NPC:` blueprint again
  brings another ally but keeps the saved design (a fresh paste is still settling); only a build with more grids or
  blocks replaces it. To change a design otherwise, give it a new name or delete its files in the npcs folder. An NPC Spawner can bring
  copies too, by its design name (`NPC Spawner: Sentry Bot`), hostile or allies.
- **Its mind, the Mecha Brain:** a 0.5 m block (Automation > Mecha Brain: the Event Controller's case under
  the Grid Warper's emitter, a glowing brain in its dome). A mech acts on its own (walks, follows, fights, takes orders)
  only with a working one on it: built, switched on, powered. Without one, hostile or yours, it stands by where it is,
  picks no targets, fires and mends nothing, and only a pilot moves it. `grid_npc_brain_required=false` in tuning.ini
  turns the rule off.
- **Any shape:** up to 4 legs a side (`Left Leg 1`-`4`, `Right Leg 1`-`4`; unnumbered ones are numbered
  front to back) walk in turns, in a wave or together, each swinging only as far as keeps it clear of its neighbours;
  more legs or arms than that are carried as body. With no arms, guns on its torso and legs aim by turning the body and
  the torso on its waist; no head is needed.
- **How it moves:** it is the game's own NPC (the renegade's AI and health) with an invisible body (the puppet,
  Mod SDK content), wearing a real copy of your grids, spawned from the blueprint the mod saved
  (`%APPDATA%\SpaceEngineers2\GridRobotics\npcs\<name>.blueprint\`). The game walks it (its navigation and character physics); the
  mod moves the grids with it each tick. The head and legs copy the NPC's own animated skeleton (the game's walk,
  run and look animations, bone by bone: thigh, shin, foot, head), turned at your hinges and rotors, so it walks and
  runs the way the game's NPCs do, at its own size's pace: the mod records one whole cycle of the NPC's walk, run and
  sprint and plays it back timed by the body's own stride (a step as long as its legs reach), so a big body takes long,
  slow strides without its feet skating, a small one quick ones; standing still, it stands as the NPC does. Where that skeleton isn't available (a dedicated server) the mod's own walk cycle
  is used. A cockpit or seat on it says where its front is (without one, the main grid's forward); if the limbs named
  left are on that front's right side (or, without names, its feet point back), the mod turns it round. A big body walks
  and runs a little slower than the NPC would (its legs follow the animation smoothly, a moment behind); it moves at
  most 4.5 m/s, never sprints (the game dents grids that hit things at 5 m/s and breaks them at 7) and never crouches
  (the game's crouch throws one of its big legs up in the air), its feet never
  dip into the ground (the ground right under each foot is found as it walks, slopes and bumps included, and the body
  rises just enough), and its blocks keep clear of its own small NPC. While it walks it is on the game's ragdoll
  collision layer, so it doesn't push characters (you, its NPC, others) or collide with other grids or the ground;
  shots still hit it. Its wreck and any limb that falls off go back to the normal grid layer and land like any grid.
  `grid_npc_ghost_layer=0` in `tuning.ini` turns this off.
- **The game's trash removal:** a body's grids belong to its NPC, so the game counted them towards its limit for
  NPC-owned grids (200,000 PCU; a body is some 37,000 across its grids). Past it, the game deletes NPC grids, smallest
  first, until they're under 150,000. With a few bodies about, that took a newly stood-up body (its NPC was left
  without one), parts of others and the world's own stations. So:
  - **Pinned:** a body's grids are pinned with the game's own pinning ("required for gameplay"), so it never takes
    them.
  - **Not counted:** the bodies don't count towards that limit. The game's cleanup only runs when the NPC-owned grids
    are over it without them.
  - **Powered down:** a powered-down body is the player's, unpinned, and counts as theirs.
- **Its guns:** every arm with a fixed weapon block (a gatling, a rocket launcher; not a turret) is a gun arm: it
  turns at the shoulder so its weapon points at its target, and fires (with the blocks' own firing animations) once
  it points at it. The guns choose their own target: the closest enemy in sight within its guns' own range (the range of the rounds they are loaded with, as for
  those blocks on any grid), a character hostile to
  its NPC (players for hostiles, hostiles for your allies, rival factions), another body NPC, or a grid of a hostile
  owner (its nearest block); only targets one of its gun arms can turn to. Whatever is shooting at it (a character
  whose weapon fires its way, another body NPC, a turret) comes first, then the NPC's own AI target (so the guns shoot
  what the NPC moves and faces to fight), then the closest; it keeps a target a while rather than switching for a hair.
  The body faces as the NPC does (its AI walks, patrols and turns it). A torso on a hips grid of its own (joined by a
  rotor or hinge, the legs hanging from the hips) turns on that waist toward its target, up to about 50 degrees each
  way, with the head and ahead of the gun, so the gun arm reaches out on its own side instead of swinging across the
  body; standing, the whole body turns only when its gun target is still out of reach. A torso built turned on its
  waist is turned to face the way the legs do. Its front: a gyroscope (or any block that can be named) named `front` or `forward`
  on the torso, placed on the torso's front face, or in the middle with its forward arrow pointing out of the front;
  without one, the shoulders are lined up over the hips (the left arm above the left leg). The same marker on an
  unarmed arm (its hand, say) turns that arm, hanging, so the marked block faces forward; a gun arm's forward is its
  gun's barrel.
- **Powering one down to build on:** a hostile body NPC whose batteries you shoot off (or that runs them flat) powers
  down the same way, and is then yours: switched back on, it fights for you. Switch one of your own body NPCs' power off (any of its grids: the cockpit's
  power toggle, or the control panel), or leave it without a working battery (every one destroyed, switched off or
  empty; a body built with no batteries goes by its power switch only), and it stops being an NPC: its NPC leaves, and its grids are an ordinary grid again, yours, named
  `<name> (powered down)`, which the game's physics has (it slumps or falls over). Weld, grind and build on it, then
  switch its power back on (every grid of it, with a working battery if it had any): it is stood back up (out
  of the physics, colliding with nothing, every grid in its standing place, each part set back exactly where it sat on
  the part it hangs from) in its old pose (grids you built on since come along with the grid
  they hang from) and is an NPC again where it stood, with its health counted afresh from the blocks it has now.
  **It comes together magnetically first** (about 4.5 s; `grid_npc_reassemble_s` in tuning.ini, `grid_npc_reassemble =
  off` to stand it up at once):
  - **Lift-off:** its grids lift off from where they lay and swirl round where it will stand, tumbling.
  - **Pull-in:** they are pulled into place one after another, faster and faster as a magnet pulls. The torso goes first,
    then what hangs from it, out to the hands and head.
  - **Lightning and sound:** blue lightning runs from each part it hangs from to the part being drawn in,
    flickering, and the game's hand-welder sound plays.
  - **Snapped joints:** its design is taken before it flies, so a joint that snaps on the way doesn't matter; the NPC
    stands whole.
  The changes are that bot's own: new NPCs of its name still come from the saved design. (After the world is reloaded the
  old pose is forgotten: switched on, it stands up as it lies.) One with neither legs nor a gun on an arm stays a grid
  when switched on (it would only go down again) until you give it one; a piece broken off a powered-down body stays a
  grid too.
- **Driving one:** sit in the cockpit (or a seat) of one of your own body NPCs and it is yours to drive: its AI rests
  while you are in it. **WASD** walks it the way the cockpit looks (W toward where it looks; A, D and S step aside and
  back while it keeps facing your aim; its legs are steered directly, as your keys steer your own character, at the
  body's own pace, and it turns toward your aim at a big body's pace; hold **Shift** to run faster, as your own character
  does, never past the safe speed for its legs), the cockpit's **targeting reticle** (the game's own, as in a ship: target-based
  gyro mode, moved with the mouse; it shows on a body's cockpit though the body has no gyroscopes) is where it faces,
  turns its torso and aims its gun arms, shooting from the hip: each gun arm's upper arm hangs down beside the body,
  a little out, and its forearm (with the gun) turns at the elbow to the reticle, like a quick draw, the upper arm
  swinging forward as you aim up so the forearm never folds back onto it (left to its AI, a gun arm turns at the
  shoulder like a turret instead), and holding the **left mouse button**
  fires them. The guns close in on what the reticle covers: the first thing under it as your camera sees it (first
  person, or from behind the body; the body itself and you don't count), not a point far off along it, so the rounds
  land on the reticle instead of passing under it (the guns hang well below the cockpit). Get out and its own AI takes
  over again (following you, fighting on its own). In the angular gyro mode
  (no reticle) it aims straight ahead of its body. In sight means nothing solid, such as the ground, is between the gun and some part of
  the target; an arm fires when its line of fire passes within about half a metre of the target a few metres away
  (widening with the distance to 2.5 m), and never while its own body (a leg, its other arm, its torso) is in its line
  of fire, driven or not. On a new target its head turns to it first, the gun follows about half a second later and
  it opens fire after a second. A new target
  is chosen when the old one dies or is destroyed, stays out of sight, or (a grid or a body NPC) takes 10 s of fire without losing
  anything (it is then left alone for 12 s). A gun arm aims only out on its own side of the body (never
  across it), down to about 75 degrees below level (what stands at its feet included) and up to about 70 above, and it
  can't pass through the torso: posed into it, it stops where it met it and eases back out to its
  side; an arm (and the torso turning on its waist) never swings its far end faster than the safe speed (4.5 m/s). Against another body NPC it aims at the middle of that body's torso.
- **Parking one:** press the cockpit's parking brake key (the game's own key for it, P unless you changed
  it) while sitting in one of your body NPCs, or press **P** on foot while looking at one (within 40 m), and it is
  **parked**: its NPC's own AI rests (its behaviour tree paused, its walking stopped), so it stands where it is and
  doesn't follow you, back away or turn round. It still turns its torso, head and guns and fires at what comes into
  their reach, like a sentry. At its controls you can aim and fire but not walk it. Press again to unpark it: its AI takes
  over again and it follows you. The HUD says which. A body in the air can't park (land it first). Its parking brake key
  doesn't touch its landing gears (`BodyParkingBrakePatch`: CubeGridComponent.ToggleParkingBrakesInternal on its cockpit's grid).
- **Flying:** a body with thrusters flies when they lift more than its weight (a little more: 108 %). Every
  thruster on it counts, on its torso, legs or arms, each pushing as hard as the game lets it here (its max, 0 when off,
  unpowered or out of fuel, times its kind's efficiency in this air: atmospheric thrusters weaken with height, ion ones
  in air), each its own way (as its part is turned now). Its weight is its grids' mass.
  - **Driving:** at its controls **Space** lifts it off and climbs, **C** comes down, **WASD** fly it (the cockpit's own
    keys); with nothing pressed it hovers, as a ship does with its dampeners. Down onto the ground with nothing held up, it
    lands and walks again. Flying it level reaches `grid_npc_fly_speed` (30 m/s), up and down `grid_npc_climb_speed` (12).
    It turns toward your reticle as it flies, and its guns aim and fire as on the ground.
  - **On its own:** an ally whose place behind you is well up (more than 6 m: you're on a cliff or flying) or far off (60
    m) flies there, hovers by you while you're in the air and lands by you once you're on the ground. A hostile one flies
    up to a target more than 8 m above it, to a spot within its guns' reach a little over it, and comes down when the
    target is back down. Parked, piloted or legless bodies don't fly on their own.
  - **How it moves:** the mod's own flight, not its NPC's: each tick the push it wants (toward the velocity asked, in
    about half a second) is split along its upright frame's six ways, each as far as its thrusters that way can push,
    gravity holding it down; its NPC is carried with it, at rest, and the game's thrusters show it: each one's flames (and
    its power draw) its share of the push asked of its way (`ThrusterComponent.ThrustOverride`). Its grids still collide
    with nothing as it flies (as when it walks): it never sinks into the ground under it (a ray down every tick).
  - **Its body in the air (natural movement):** its torso is the centre of its mass: the whole body leans about it into
    where it flies (up to `grid_npc_fly_lean_deg`, 20 degrees, forward as it flies forward, to its side as it slides).
    Its legs and free arms hang, each on a damped spring toward where it would hang, and resist what moves them: they
    trail as it speeds up (the legs swing back as it pushes forward, out and in as it slides), a leg's own thrusters push
    it a little (its joints hold it back), and thrust up bends its knees under the load. Lifting off it eases into this
    pose (0.6 s), landing back into its walk (0.4 s).
  - **Power:** flying draws on its batteries as any thruster does; a body whose batteries run flat in the air powers
    down and falls as a grid. `grid_npc_flight=off` in tuning.ini turns flight off.
- **Too close:** a target too close for its guns to get on (within about half its height: at its feet, under an arm,
  behind its own leg; none of its guns on it for a moment) makes it back away from it, facing it, walking backwards
  (its walk played backwards), a little faster than it walks, until a gun gets on the target, it is about its own
  height away or 6 s have passed; blocked, or with the target keeping up with it, it tries other ways round (up to
  three), and if none works it stops for a moment and starts again; then it fights on as before.
  Its own AI rests meanwhile (as it does for a pilot) and takes over again after. It picks a clear way first: straight
  away from the target, else up to about 70 degrees round; never into a wall or over a drop of more than 2.5 m (no clear
  way: it stays, and looks again two seconds later). Allies back away too (they follow you again after); a driven body
  doesn't (you drive it). A target close by (within about its own height) is never set aside, given up for being out
  of sight or swapped for another it can see (running round it, under its arms or beside its legs, its own body or the
  deck at its feet may hide it): it backs away from it until a gun gets on it.
- **Fast targets:** its guns lead a moving target (aim where it will be: by its motion over the moment the arm takes to
  turn, and a rocket's flight), and its gun arms swing up to about twice as fast as before (the hand up to 7 m/s: the
  arms don't touch the ground, so they needn't keep to the body's speed limit), so a target running round it is kept
  in its sights.
- **Sideways:** walking sideways (strafing, its AI's or driven with A and D), its legs step sideways as its NPC's own
  strafe animation does, learned as its walk is (and played at the body's own pace), instead of striding forwards.
- **A gun held across the hand:** a weapon whose barrel points well off the arm's own line (more than 50 degrees: a
  rocket launcher on its side mount, where a gatling gun on the end of the arm points along it) is aimed by the hand,
  AI or driven: the arm hangs beside the body with its elbow a little bent, swinging forward as it aims up, and the
  hand turns at its wrist to point the gun, which hangs below the wrist in line with the forearm. Swinging the whole
  arm to aim such a gun would hold the arm out sideways, and turning the forearm would twist the elbow's joint out of
  line. The log says which way each arm holds its gun ("the gun along the arm" or "the gun across its hand"). Arms without a
  weapon hang down beside the body and swing opposite their own leg, following the game's walk animation, with a bent
  elbow and a slow sway when standing. The head looks at what it is shooting at (otherwise it moves as the NPC's head
  does), tipping down and up only as far as it clears the torso (worked out from the blocks, a cockpit on the head
  included; tipped further, the physics shoved them apart and a pilot's camera jolted). The NPC's own rifle isn't
  drawn and doesn't fire (only that NPC's: your own tools and weapons are never hidden, even standing between a body's
  legs). Turrets on it aim by themselves. A **hostile** one (from an NPC Spawner or a wave) has its weapon blocks
  stocked with their own ammo (Gatling ammo boxes, or rockets for a rocket launcher), so either gun works on either arm.
  **Yours** (an ally, or a showcase) keep the ammo their blueprint holds: give them ammo to fire. Every body's
  **batteries** keep the charge they spawned with (charged or not, as the blueprint has them); the mod never tops
  them up (before, each battery got 3 Power Cells, which only the small battery takes).
- **Hits and health:** the blocks are the hit box (the small invisible NPC inside takes no direct hits). The NPC's
  health bar is how much of the body is left: mostly how many of its blocks remain (shot away, or on a limb that fell
  off, counts as gone), a little how damaged they are. It shows above the head (or above the torso once the head is
  shot off). A limb whose joint is shot off falls away (the torso's blocks count extra). Every block lost costs more than
  its share, a block shot away (not on a limb that fell off) more still (the bar drops fastest at first); the bar is empty, and the NPC dies, when about 36 % of the body is left,
  or 40 % of its torso (the main grid), or when it can neither walk nor fire (both legs and every gun gone). When it
  dies the body falls as a wreck; after 20 s the mod lets go of its joints and removes its grids one at a time.
- **PCU:** a body is a real grid and counts toward the world's PCU like any other (a Sentry Bot is about 37,000).
  When NPC grids pass the game's PCU limit, the game's own cleanup removes the smallest NPC grids, body parts
  included, as it would for any NPC grid.
- **No legs:** with both legs shot off it goes down where it stands, onto its back, and stays there as it fell (it
  doesn't turn on the ground): the NPC lives on, so it still picks targets, and its head and gun arms still look and
  aim. It lies on the ground as the ground is there: on a slope or a dune it is tipped to lie along it (up to 35
  degrees) and lowered or raised until it rests on it (rays down under its low points, felt again every half second in
  case the ground is blown away), instead of on a level floor through its NPC's feet that would leave it hanging over
  the downhill side.
- **Sounds:** its joints sound like the game's own hinges and rotors: a joint that turns (a leg striding, an arm
  swinging or aiming, the head looking round, the torso turning on its waist) plays its hinge's or rotor's own start,
  running and stop sounds, as when a player turns one. Landing gears on it (feet, say) make no sound (their lock
  clicked each time a foot came near the ground); a powered-down body's sound as usual. Its NPC never speaks (the
  game's NPCs call out targets, reloads and cover: from a robot those voice lines were out of place).
- **Saved worlds:** bodies saved with a world aren't brought back to life: when the world loads, the mod removes any
  grid named "... (body)" (with the limbs joined to it) and the NPC standing in it.
- **Limits:** skins are not copied (colours are). In multiplayer only the host sees the health bar over the head and the rifle
  hidden (other players see them at the NPC's feet).

## 5. The NPC Spawner block

- **What:** a block in the build menu (**Automation**, beside the Timer Block) called **NPC Spawner**. It is the game's
  own Timer Block under another name: the same model, the same materials and build time, the same durability, and it
  breaks apart the same way. Its timer works as a timer's does (set its delay, start it, trigger it now, or trigger
  it from a button, a sensor or another timer); each time it fires, NPCs stand up on top of it.
- **Which NPCs:** its name (in the control panel) says which:
  - `NPC Spawner`: one hostile Rifleman.
  - `NPC Spawner: 2x Rifleman, Sentry Bot`: all of those, each time it fires.
  - `NPC Spawner: Rifleman | Sentry Bot`: one of those at random, each time.
  - add `ally` (`NPC Spawner: ally 2x Rifleman`) for allies, who follow you and fight for you, instead of hostiles.
  - the types: `Rifleman`, or one of your grid NPCs by its design name (`Sentry Bot`); counts as `2x`,
    `x2` or `2`. A name it doesn't know is noted in the log, with the types it does know.
- **Limits:** at most 12 NPCs each time it fires; at most 2 hostile grid NPCs up at once (`grid_npc_cap`).
- **Building it:** `tools/spawner/make_spawner_mod.py` writes its Mod SDK content (copies of the Timer Block's
  definitions with its own ids, its own block kind in the Timer's build-menu group); `build.py` builds it with the
  rest of the mod's game content.

## 5a. Hostile ships from your blueprints

An NPC Spawner named after one of the player's saved blueprints (`%APPDATA%\SpaceEngineers2\AppData\Blueprints`; the
name alone when it isn't an NPC type or a grid NPC design, or `Ship: <name>` always) brings that ship each time it fires
(`Game/HostileShips.cs`). It's owned by the game's hostile NPC identity, so its turrets fight the player with the game's
own targeting. It must have a cockpit, thrusters and weapons, or it's refused (the HUD says why).

- **Its path:** it starts `ship_spawn_distance_m` (2000) from the spawner, on a line past it, level with a planet's ground
  at `ship_altitude_m` (250) over it, at `ship_cruise_mps` (60).
- **Engaged** (the player within its weapons' reach): on a planet it circles above the player, its nose on them, never
  lower than `ship_min_altitude_m` (80) over the ground; in space it circles round them. It flies at `ship_combat_mps`
  (45). Its fixed guns fire while the player is within 5 degrees of its nose; its turrets aim by themselves.
- **Obstacles:** it looks ahead along its way and climbs (planet) or turns aside (space) from what's there.
- **Leaving:** out of reach for 15 s it goes on its way; after 8 km travelled without being engaged, or 20 km from the
  player, it's removed. With its cockpit or every thruster gone it's let go: a wreck on the game's physics.
- **Flight:** the plugin decides its velocity and spin each tick; a small engine job (`src/HostileShips`, compiled as a
  mod's script) applies them to its main grid. Changes of velocity are limited to `ship_accel_mps2` (15).

## 5a1. The Future Tech module

Future Tech's extra turret features, together in `FutureTech/` and under one switch (`future_tech` in features.ini; each
also has its own). Future Tech: Weapons & Tools has no scripts and works without any of them: they add to its blocks once
a world loads them. Light menus on moving parts (5a2), the camera hotbar (5a3), and:

**Artillery arcs** (`artillery_arcs`; `FutureTech/Ballistics.cs`, `ArtilleryAim.cs`). A round falls when its definition
says it's affected by bullet drop (`SimulatedProjectileDefinition.IsAffectedByBulletDrop`, which the game itself never
reads: without the plugin such a round flies straight like any other). Future Tech marks its Plasma Artillery, Cruiser,
Battleship and Super-Heavy shells; any mod's marked rounds fall too.
- **In flight** (server, a prefix on `ProjectileSystemSessionComponent.SimulateProjectiles`): each tick, before the game
  moves its flying rounds, a marked round in gravity gains that gravity in its velocity and turns its nose along it. The
  game then moves it, sweeps for hits along its nose and explodes it as always, so hits, blasts and ammo all follow the
  arc. It falls only once it has covered `artillery_straight_fraction` (0.5) of its Range (the game's own
  `DistanceCovered`); before that it flies straight. In gravity it flies up to `artillery_reach_m` (20000) before it
  bursts in the air (its Range is meant for a straight line); in space it flies as before. `artillery_gravity` (5)
  scales the pull. The turrets' aim, sight checks and crosshair aim use the same straight-then-falling path.
- **Turrets aim for the arc** (`AutoTargetingComponent.AlignToTarget`, its call of `GetTargetPosition` swapped): at the
  point their shells must leave towards for the flattest arc that meets the target's block where it will be, leading the
  target and allowing for their own ship's motion. So they tip up as far as the shot needs and fire once aligned.
- **At a turret's controls** (`DirectControlConvergeTargetingComponent.OnGetConvergencePointJob`): the game bends a shot onto
  what the crosshair is on in a straight line; for a falling shell it's bent onto it along the arc instead (up to
  `artillery_max_correction_deg`, 30, off the barrel; looking up to 10 km out). With nothing under the crosshair (aim at
  the sky to lob) the shell leaves along the barrel.
- Gravity is read on the server's own frame (every gravity field's pull summed), never in the game's jobs: each shell and
  turret works with what it felt the tick before. A field pulls only while it works and only inside its reach, as the
  game's own trigger area has it (a sphere of AffectDistance for planets, else a box of that half-size turned with the
  generator): the pull formula alone never reaches zero, so without that check shells fell in space.

**Indirect fire** (`indirect_fire`, needs `artillery_arcs`; `AutoTargetingComponent.VerifyRules`, its answer passed through
`ArtilleryAim.Sight`). A ship or base the game finds hidden from a turret (its straight line blocked, or below the gun's
lowest tip) is taken anyway when an arc within the gun's tip reaches it clear: the flattest, else the steepest, followed
in 24 rays (the first thing met must be the target or within 3% of the way of its mark). Checked once a second a target
(`artillery_indirect_check_s`). The turrets' tip still limits it: the Plasma Artillery's guns reach 40 degrees, the ship
turrets' 45.

## 5a2. Light menus on moving parts

`FutureTech/TurretGlow.cs`: the game's lit-material swap (a light menu's ColoringMaterialSwapper) lights only a block's own
models. For every block with a light menu and moving parts (a turret's head, a spinning oculus), the plugin lights the
mesh parts its swap lists on those moving parts too: the swap's lit material in the menu's colour and brightness while
the block works, their own look while it doesn't. A mod lists its moving parts' glow names in its swap for this; they
match nothing on its own block models, so without the plugin the menu changes nothing there. Future Tech's turrets list
theirs (L.A.S.E.R tools/glow_parts.py, turretbase.moving_glow).

## 5a3. Camera hotbar

`FutureTech/CameraViews.cs`: the game hides the hotbar at every turret's controls (AutomatedWeaponInputHandlerComponent.Activate),
and a hidden hotbar ignores its number keys. A turret whose controls pass Toolbar on to the cockpit (a camera: Future
Tech's Camera Turret and Pilot Camera; the game's turrets keep it) gets it shown again. Future Tech has no scripts: its
cameras work without the plugin, just without the hotbar.

## 5a5. Elbow Joints

Content `tools/elbow/forge_elbow.py` (Blender: models, collisions, icons) and `tools/elbow/make_elbow.py` (definitions):
per size (2.5 m, 0.5 m) the game's rotor and hinge copied with models of their own: Elbow Joint (a rotor base), Elbow Rotor
Head (its turntable), Elbow Hinge (a hinge base: the fork) and Elbow Hinge Head (the knuckle and top plate), on one card
(Mechanical, Elbow Joints). One entity can't hold two joints, so `Game/ElbowJoint.cs` (feature `elbow_joints`) adds the
Elbow Hinge to the turntable's new grid as the Elbow Joint builds it (`RequestSpawnTop` -> `GridBuilder.BuildOne`), on top
of it if its space is free, in the turntable's colour and build state; the hinge then builds its own head. Off: the
turntable alone; an Elbow Hinge is placed on it by hand.

## 5b. Gravity Waves: the Gravity Wave Gun and the Tractor Beam Turret

A copy of the Tractor Beams & Gravity Waves Workshop mod, built in: its content in the plugin's SDK project and its
scripts compiled the way the game compiles a mod's (`tools/sync_script_mods.py`, `tools/script_build.py`). The plugin
adds their engine jobs to each world itself (`Game/ScriptMods.cs`), so no `-loadScripts` is needed. Every id is the
plugin's own, so it never clashes with the Workshop mod (running both gives two of each).

- **Gravity Wave Gun:** grabs a loose grid within 40 m (70 t in 1 g, up to 2,200 t in zero g); right click held steers
  it (W/S, A/D, Q/E, Shift + W/S). **Shift held turns it any way with the mouse**: the mouse's look goes to the grid and
  the view stays still.
- **Tractor Beam Turret:** grabs grids up to 150 m and 25,000 t and keeps holding when you leave its controls. At its
  controls (keys read by the plugin: `Game/TractorInput.cs`), **right click held turns what it holds with the mouse**
  (the turret's aim stays; right click doesn't reload it) and **Shift + W/S** move it nearer or farther.
- Their beams take the suit's or the turret light's colour; stations and piloted grids are refused.

## 5c. The Signal Jammer

The game's small antenna with its ids swapped (`tools/signaljammer/make_signal_jammer.py`, Automation > Signal Jammer;
`Game/SignalJammer.cs`). Its name lists the grids it jams: `Signal Jammer: Pirate Frigate, Raider 2` (after the colon,
commas between; a name with no colon is one target). Once a second each working jammer switches off the antennas
(`AntennaComponent` blocks only) of grids of those names that are hostile to its owner (`IRelations`), while it is within
that antenna's own range (`AntennaDefinition.MaxBroadcastRange`). A jammed antenna carries ` [jammed]` after its name, so
a jam outlives a save; once no working jammer holds it, it is switched back on and its name put back. Antennas that were
off already are left alone. Feature switch: `signal_jammer`.

## 5c-2. Grenade weapons and the Guided Rocket Launcher

The Grenade Launcher Turret (`tools/grenadelauncher`, a copy of the game's 2.5 m Rocket Turret with a rotary-barrel
head) and the Mine Layer (`tools/minelayer`, a 2.5 m fixed weapon) fire rounds of their own; `Game/GrenadeWeapons.cs`
catches those shots (`ProjectileSystemSessionComponent.ShootProjectile`) and throws the game's frag grenade from the
muzzle instead, at the start of the next server frame, armed with its fuse set to start later. The launcher's grenade
(60 m/s) starts its 3 s fuse at its first contact with anything but its own ship, or after 120 s; the turret aims for its
arc (`FutureTech/ArtilleryAim.cs`, gravity times the physics' multiplier). The layer drops a cluster (the shot's frag and
up to five more from its inventory and conveyors); its mines go off when a grid other than their own ship, or a
character, touches them. The ground, other mines and their own ship never set them off. In space they slow to a stop.
Each ship's grenades share a collision group, so they never meet each other. Feature switch: `grenade_weapons`.

The Guided Rocket Launcher (`tools/guidedrocket`, the game's hand rocket launcher with a round of its own):
`Game/GuidedRockets.cs` turns the player's guided rockets in flight (2.5 rad/s at most) onto their line of sight while
Ctrl is held. The shot camera skips these rockets. Feature switch: `guided_rockets`.

## 5c-3. Energy Blade, Energy Shield and melee

The Energy Blade (`tools/energyblade`, the 2.5 m Spotlight's definitions with a model of its own; `Game/EnergyBlade.cs`)
draws a 10 m ion-flame blade on the client while it works; at the server frame's start its line, swept from last frame,
damages other grids' blocks through `GridDamageReceiverComponent.DealDamage` (never its own ship). Switch `energy_blade`.
The Energy Shield (`tools/energyshield`, the Gravity Generator at half size; `Game/EnergyShield.cs`) takes its radius from
the generator's AffectDistance (gravity kept at 0) and draws 400 + 20 a metre; it stops flying rounds and hitscan shots
from outside, pushes other grids, loose objects and NPC characters out, and holds its ship off the ground. Switch
`energy_shield`. Melee (`Game/GridNpcMelee.cs`, `RigViewSwing.cs`): rig states swing1 to swing4 (in turn or at random,
`Rig.SwingRandom`), a dynamic swing for blade arms, the program switch `MechProgram.Melee`.

## 5d. Turning features on and off

`%APPDATA%\SpaceEngineers2\GridRobotics\features.ini` (`Core/Features.cs`, written with everything on the first time
the plugin runs, read as the game starts; a newer feature's line is added): `debug_log` (off unless set: `ModLog.Write`
lines are skipped, `ModLog.Error`/`Always` still written), `grid_npcs`, `orbital_api`,
`gravity_waves`, `hostile_ships`, `elbow_joints`, `signal_jammer`, `grenade_weapons`, `guided_rockets`, `energy_blade`, `energy_shield`, then the Future Tech module: `future_tech` (all of
it), `light_menus`, `camera_hotbar`, `artillery_arcs`, `indirect_fire` (needs `artillery_arcs`), each `on` or `off`. A feature
that's off isn't patched into the game and runs nothing (its patch classes carry `[Feature]`); one under a switch that's
off is off too. Its blocks and items still load, so a world that holds them still opens. A file of an older layout is
written again in this one, every switch kept.

## 6. Content

- **Sounds:** the game's own audio events (`sounds.json` names them), played through its audio engine, so the
  in-game volume options apply. The mod ships no sound files.
- **Everything else:** the game's own (turret, battery, ammo, NPCs, weapons, explosions); nothing of the game's is
  copied.

## 7. Settings, log and tools

- **The projectiles sheet** (`design/sheets/projectiles.json`): the beacons, one for each orbital (colour and item in
  `orbitals.json`): throw speed (16 m/s), lob (0.25 m up a metre ahead), bulb light (400).
  - After a change, `python build.py`; `tools/sheets.py` checks the sheet before every build.
- **Log:** `%APPDATA%\SpaceEngineers2\GridRobotics\gridrobotics.log`.
- **Optional settings:** `%APPDATA%\SpaceEngineers2\GridRobotics\tuning.ini`, one `key=value` per line, for example
  `orbital_round_gap_s=0.25` (section 1), `beacon_ground_lift_m=0.18` (how far a beacon at rest on terrain rises
  onto the ground as the game draws it), `grid_npc_cap=2`.
- **Tools:** `build.py` builds the mod; `install.py` (or `Install.bat`/`Uninstall.bat` on Windows, `install.sh`/
  `uninstall.sh` on Linux) installs or removes it, with a "Grid Robotics SE2 Prototype" shortcut. All of them are Python 3.
