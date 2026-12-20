# Contributing

Thanks for helping. Everything in this repository has to stay **original, or from Space Engineers 2 itself**:

- No models, textures, sounds, names or text taken from other games or media, including fan rips and "inspired by"
  recreations of another game's characters or factions.
- No files copied out of Space Engineers 2. The plugin references game content by
  ID and compiles against the game's DLLs, but never ships them. Decompiled game code stays on your machine.
- Generated assets come from this repository's own tools (`tools/`). Sounds are the game's own audio events
  (`design/sheets/sounds.json`). If you add a hand-made model, say in your pull request that you made it and that you're contributing it under
  this repository's license.

## Workflow

1. Fork, then branch from `main`.
2. `python build.py` must pass: the design sheets' checks, then the build.
3. Test in game: install your build with `python install.py`, play a round (call each orbital, trigger an NPC Spawner and fight what it brings), and
   check `%APPDATA%\SpaceEngineers2\GridRobotics\gridrobotics.log` for `ERROR` lines.
4. Open a pull request saying what changed, how you tested it, and anything you weren't able to test.

## Code notes

- Engine work that adds or removes entities runs at the start of the simulation frame
  (`SessionUpdatePatch.Prefix`). Doing it after the frame trips the game's replication bookkeeping.
- Each Harmony patch class loads on its own. Check a new patch target offline first with `tools/PatchProbe`
  (some game methods can't be patched).
- Gameplay numbers belong in `design/sheets/*.json`, not in code.
- Prefer the game's own systems (damage, explosions, navigation, blocks) over imitations, so behaviour matches the
  rest of Space Engineers 2.
