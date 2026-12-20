using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The Robotics category's "Info" tab: the editor explained a topic at a time. The topics are listed on the left; the one
/// picked is written out on the right in large type, short enough to fit the page (no scrolling: the game's theme styles
/// Avalonia's scroll bars its own way). Built as the editor is: plain panels and text.
/// </summary>
sealed class InfoTab : Border
{
    readonly IBrush _bg = B(0xF0, 14, 18, 24), _fg = B(0xFF, 222, 228, 235), _dim = B(0xFF, 150, 160, 172), _btn = B(0xFF, 44, 56, 70), _btnOn = B(0xFF, 30, 120, 170),
        _head = B(0xFF, 240, 190, 70), _key = B(0xFF, 130, 200, 255);
    static IBrush B(byte a, byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(a, r, g, b));

    readonly StackPanel _page = new();
    readonly Canvas _pageHost = new() { ClipToBounds = true };   // (the page scrolls inside it)
    double _scroll; TextBlock _more;
    readonly List<(string Title, Border Button)> _topics = new();
    int _at;

    // each topic: its title, then its lines. A line that begins with "#" is a small heading; one that begins with "@" a key
    // (or a short name) and what it does, split at a tab; the others are points. {id}: the hotkey of that id as it is set.
    static readonly (string Title, string[] Lines)[] Topics =
    {
        ("Start here", new[]
        {
            "The Grid Rigging tab is an animation editor for your mechs, robots and other grids with hinges, rotors or pistons.",
            "A mech moves by itself already: that is its dynamic animation. You only need the editor to change how it moves.",
            "#The three panels",
            "Left: which mech you are working on, and the list of its parts.",
            "Middle: a picture of the mech. Drag its parts to pose it.",
            "Right: its states (idle, walk, run, aim and so on), and the clip of the state you picked.",
            "#The quickest way to make an animation",
            "1. Pick a state on the right, for example idle.",
            "2. Press \"Custom: from dynamic\". The mod's own animation for that state is copied into a clip you can edit.",
            "3. Pick a key on the time bar, drag parts in the picture, and press Play to watch it.",
            "4. \"Play on mech\" plays it on the real mech. It is saved as you go.",
            "\"Back to dynamic\" throws your clip for that state away and the mod animates it again.",
            "#Short names used in the editor",
            "@FK\tForward kinematics. You turn one joint and only the parts hanging from it move, like bending a finger at one knuckle.",
            "@IK\tInverse kinematics. You move the end of a limb (a hand or a foot) and the joints above it turn by themselves to get it there, as your elbow and shoulder do when you reach for something.",
            "@GK\tGravity kinematics. A real copy of the mech on the game's physics: its parts fall, swing and can be thrown, and Clip records what they do.",
            "@DDK\tDesignated dynamic kinematics. You designate a hand or a foot as its limb's leading point; with DDK on, the rest of the limb follows that point (in the editor, and an arm aiming in the world).",
            "@C.O.M\tCentre of mass. In the editor: the part that stays put while you pose. Normally the body (torso).",
            "@NPC\tNon-player character: one the game moves, not a player. A grid turned into an NPC walks, fights and follows you by itself; its body is your grid, carried by an invisible puppet.",
            "@BP\tBlueprint: a saved copy of a grid. \"BP: on\" edits the design itself, so every mech built from it gets the animation.",
            "@HUD\tHeads-up display: the game's read-outs and notices on the screen.",
            "@UI\tUser interface: the panels, buttons and sliders.",
            "@API\tApplication programming interface: a set of ways for programs to work with each other. The Orbital API is this plugin's part with the relays, beacons and warps (see its topic).",
            "@WASD\tThe walking keys: W forward, A left, S back, D right.",
            "@H, C, g1\tTags in the parts list: H a hand or foot (its limb's leading point), C the C.O.M, g1, g2 and on its control group.",
            "@m, m/s, deg, s, 2x\tMetres, metres a second, degrees, seconds; 2x is twice as strong (1x: the game's own).",
            "Every key and click is in the Hotkeys topic.",
        }),
        // (its lines are written as it is shown: RigHotkeys.InfoLines, the keys as they are set now)
        ("Hotkeys", Array.Empty<string>()),
        ("The picture: dragging parts", new[]
        {
            "Each part with a joint has a square handle. Drag the handle and its joint turns.",
            "The body (torso) has a hollow square at its middle: drag it up and down to raise and lower the whole body, sideways to turn it; with Shift, to pitch and roll it.",
            "A regular grid's main grid has the same square: it moves the whole grid in the editor (and in GK) and keys its \"whole body\" rows into the clip. The grid in the world moves only by its joints' own motors.",
            "Hands and feet: a part that carries a landing gear or a magnetic plate is a hand or foot by itself (H in the list). Drag it like any part; with DDK on for its limb it leads the limb.",
            "A rotor has a thin white ring in twelve sections: grab it at any section and drag round to spin it (the section under the mouse shows thick). Seen edge on, it turns the way the mouse moves along the section you hold. A hinge seen end-on has a dot: drag across it to twist it.",
            "Right-drag turns the view. The mouse wheel zooms. {cam_fwd}, {cam_left}, {cam_back} and {cam_right} fly the view forward, left, back and right, {cam_up} and {cam_down} up and down, and {cam_roll_left} and {cam_roll_right} roll it (Shift: faster; Camera speed on the top bar sets how fast); right-drag then turns it about the place it has flown to. With Orbit Cam off it turns where it stands instead, and the wheel moves it forward and back. 3D, Back, Side and Top set the view and bring it back to the grid.",
            "#FK and IK",
            "FK: only the joint you grab turns.",
            "IK: the joints above it in the same limb turn too, so the part goes where you pull it (pull a hand and the elbow and shoulder follow).",
            "#While you hold a part (left button)",
            "{roll_left} and {roll_right} twist it about its own length. Its handle stays under the mouse. A rotor (held by its ring or its handle) turns about its own axis.",
            "Shift or Ctrl + mouse wheel pushes it away from you or pulls it nearer.",
            "A right click keeps the pose as a key here and starts the next one a little later in time. Alt + right click keeps what you moved so far as a sub-key (see Keys).",
            "#Zero",
            "\"Zero this pose\" puts every part back as built at this key. \"Zero part\" does it for the picked part.",
        }),
        ("Constraints and drag speed", new[]
        {
            "#Constraints: on",
            "A joint turns only about its own axis and only as far as its block allows: a hinge's or rotor's limits, a piston's travel. What you make is a pose the real blocks can take. A blueprint's design reads them from its blocks when it is imported; one imported before reads them the first time GK builds it (press Start over then).",
            "#Constraints: off",
            "No limits. Hold Shift while dragging and the part goes any way with the mouse, off its joint's axis too.",
            "\"Custom: from dynamic\" then copies the whole dynamic animation, every part, exactly as the mod moves it.",
            "{roll_left} and {roll_right} twist any part freely. With Constraints on they only turn a joint that really lies along the part.",
            "#Drag speed",
            "The slider \"All joints' drag speed\" on the top bar sets how fast every joint may be dragged, all at once. Slow speeds make fine poses easier.",
            "Each joint also has its own: right click the joint in the picture, Block Options, Drag speed. Its own slider still works after the big one was used.",
            "Drag speed only matters while you edit. It does not change how fast the clip plays.",
        }),
        ("States and clips", new[]
        {
            "A state is something the mech does: idle, walk, run, back, strafe, turn, fly, parked, aim. Under fly, \"flight states\" opens seven more (hover, fly forward, back, left, right, up, down); one with no clip plays fly's.",
            "Swing1 plays as it swings an Energy Blade at a target. Under it, \"swing states\" opens Swing2, Swing3 and Swing4; the button beside it plays them in turn (skipping any with no clip) or at random. With no swing clip it swings by itself; \"Custom: from dynamic\" on a swing state copies that swing.",
            "Each state says \"dynamic\" (the mod animates it) or \"your clip\". A clip moves only the parts that are custom in it: animate just the legs, or one arm.",
            "Walk, run, back, strafe and turn clips are one stride long and keep step with the feet at any speed.",
            "#Buttons under the states",
            "@Custom: from dynamic\tCopies the mod's animation into a clip to edit.",
            "@Custom: blank\tAn empty clip, every part as built.",
            "@Back to dynamic\tRemoves your clip for that state.",
            "@Play on mech\tPlays the state on the real mech, in place.",
            "#Right click a state",
            "@State Menu\tEvery state's clips, speeds and conditions (see The State Menu).",
            "@Copy / Paste State\tCarries its clip, speed and further clips to another state.",
            "@Remove / Add / Rename\tRemove makes a mech's state dynamic again (a regular grid's is deleted). Regular grids can add and rename states.",
            "@Save State\tKeeps it in a library shared by every world (Saved states: click to use, right click to rename or delete).",
            "#Flips (right click a state)",
            "@Flip head\tTurns the head round, whatever the state plays.",
            "@Flip aim\tThe pilot's guns and tools aim the other way from the reticle (no pilot: the aim stays dynamic).",
            "@Flip head and aim\tBoth at once.",
            "@Flip Grid\tThe body turned round inside the animation: its back leads, its steps play backwards, its head keeps facing where it did. For a body put together backwards. Flip Grid on every state does all standing and walking states. Not in flight.",
            "With the pilot's seat on a flipped head, the body faces away from the view and W still walks it forward. Flipped states are marked in the list.",
        }),
        ("Keys and the time bar", new[]
        {
            "A clip is a row of keys on the time bar, each a pose at a moment; it moves smoothly between them.",
            "Click the bar to go to a time. + key / - key add and remove; < key and key > step between keys. Dragging a part where there is no key makes one.",
            "Length sets the clip's length. Loop on: round and round; off: once, holding the end.",
            "{tl_pause} pause, {tl_play} play, {tl_rewind} back to the start, {tl_loop} Loop on/off. The large time bar under the editor does the same with more room.",
            "Clip (top bar) records: while you hold a part, a key every tenth of a second (in GK, all the copy does; {gk_clip} toggles it there). Keys it passes over are replaced; the rest of the clip, sub-keys and all, stays.",
            "Any number: Ctrl + click it (or its - / + or slider), type, Enter. Esc cancels.",
            "#Right click the time bar or a key",
            "@Add a key / Copy Key Here\tA key at that time, or the copied key put there.",
            "@Key Menu\tA key's values, time, sub-keys and Fine tuning.",
            "@Loop Start / End\tYour own loop points (Clear the loop points: the whole clip again).",
            "@Copy / Paste pose, Mirror\tCarry a pose between keys; copy the left side onto the right.",
            "@Invert Clip\tPlays the clip in reverse (keys turned end to start), in the editor and on the mech. Again, or Ctrl+Z, undoes it. A clip that is the same there and back (a standing sway, a plain stride) looks much the same reversed.",
            "@Remove Keys Up To Here / All\tRemoves keys up to that time, or all but the first pose. Ctrl+Z undoes.",
            "@Loose / static key\tA loose key can be dragged along the bar.",
            "#Keys while you drag",
            "Holding a part, a right click keeps the pose as a key and starts the next one a step on (Shift or Ctrl + right click too).",
            "Holding a part, Alt + right click keeps what you moved as a sub-key of the current key. The Key Menu lists sub-keys: Play, Copy, Remove each one alone.",
            "@Time bar sections\tThe bars are cut into sections, each a tab along the top (half a second each, up to twelve). Click a tab to close that section (its keys are out of the way, the others get the room) or open it again; the bar's menu closes all but one, or opens them all.",
            "@Play modes (the bar's menu)\tMain keys and sub-keys together (as the clip is), the main keys only (the sub-keys' movements left out), or the sub-keys only (Subs only).",
            "\"Time bar: split\" shows each key's sub-keys below it; right click a mark to pick which sub-key you add to.",
            "#While it plays",
            "Grabbing a part doesn't stop the clip: what you hold stays put and each key the play head passes takes your pose. Alt + right click adds a sub-key to the nearest key; the angle bar, Undo and Redo work without stopping it.",
            "@Key while playing\tOn: a drag while the clip plays goes into its keys, as above. Off: it only moves the part for the moment; let go and the clip has it back, nothing keyed (in GK too).",
            "@Smoothing\tOn: the keys a play-time drag set, and a few either side, are evened out over time when you let go (round the loop's end), so a drag made at a slow play rate doesn't stutter at speed. The strength slider beside it: how far it reaches and how hard it blends (0.2x to 3x). Smooth clip evens out every key of every channel at once, the whole clip (Undo takes it back). A clip that doesn't loop keeps its first and last keys.",
            "@Sub-Key (top bar)\tOn: what you drag while the clip plays is kept as sub-keys on the keys it passes (let go: one per key, or added to the key's picked sub-key), so each can be played, copied or removed by itself in the Key Menu without touching the rest of the clip. Off: the drag goes straight into the keys.",
            "@Subs only (beside Play)\tOn: the clip is held as it is at that moment (without its sub-keys' movements) and only the sub-keys' movements play along the loop over it; drag parts (with Sub-Key on) to animate on the sub-keys alone. Off: the whole clip plays again.",
            "Fine tuning (Key Menu) loops the time round one key slowly; everything you change goes into that key.",
        }),
        ("The parts list and the Limb Menu", new[]
        {
            "The left panel lists every part. Click one to pick it. \"up\" and \"down\" step through them.",
            "#The tags on each row",
            "custom / dynamic: click to choose whether this clip moves that part or the mod does.",
            "g1, g2 and on: its group. Dragging a part also turns the joints above it that are in the same group. Click the tag for a list of the groups in use (or a new one); right click it for none.",
            "H: this part is a hand or foot, the leading point of its limb. C: this part is the C.O.M (see Groups, C.O.M and DDK).",
            "The first four rows are the whole body: up and down, pitch, roll and turn.",
            "#Right click a part: Limb Menu",
            "Group: a drop-down of the groups in use, plus none and a new group. Rename and Disband beside it.",
            "DDK: on or off for this limb. Hand / foot: make this part the limb's leading point. C.O.M: make this part the one that stays put.",
            "Follows: tells you which part it follows.",
            "In this clip: make this part, or its whole limb at once, custom or dynamic.",
            "Block Options (also by right clicking a joint in the picture): the real block's own settings, such as its limits, and its drag speed in the editor.",
            "Its limits are the joint's constraints in the editor. Its velocity turns the joint: in the key picked; while the clip plays, into each key the play head passes; in GK, on the real copy; in a dynamic state, in the picture only (nothing is kept). It stops at a limit (a rotor with none goes right round); set it to 0 to stop it.",
            "The angle bar sets the picked joint the same ways: in GK it turns the real copy's joint, and in a dynamic state it shows the joint turned without keeping it.",
        }),
        ("Head and Aim", new[]
        {
            "Two switches on the top bar, beside Constraints. Each is kept with the mech.",
            "#Head: dynamic / custom",
            "Dynamic: when a pilot looks around, or the mech looks at a target, the head follows that. Your clips do not override it.",
            "Custom: your clip's head joints win, even with a pilot. Turning the neck and tipping up and down are separate: animate one and the pilot keeps the other.",
            "#Aim: custom / dynamic",
            "Custom: your \"aim\" clip poses an arm while it aims. The joint that points the gun then corrects from your pose, so the gun still points at the target.",
            "A limb you leave dynamic in the aim clip aims by itself. So one arm can be yours and the other the mod's.",
            "Dynamic: the aim clip is not used at all.",
            "\"Custom: from dynamic\" on the aim state gives you the arms coming up from rest onto their aim, to start from.",
        }),
        ("Groups, C.O.M and DDK", new[]
        {
            "These three decide what moves together when you drag a part.",
            "#Control groups",
            "Hold Ctrl and left click parts, in the picture or in the list, to pick several. They light up.",
            "Let go of Ctrl: they become a group together, the first free one (G1, then G2, and so on). There is no limit on groups.",
            "Right click a part: remove it from its group, add or move it to another group, rename or disband its group.",
            "The group tag on a part's row, and Group in the Limb Menu, open a list of the groups in use. Right click a group in that list to rename it.",
            "Dragging a part turns the other joints of its group that it hangs from. Put a hand, forearm, upper arm and the waist in one group and pulling the hand moves them all.",
            "#C.O.M (the part that stays put)",
            "Normally the body (torso) stays put and everything else moves round it.",
            "Make another part the C.O.M (Limb Menu, or pick one part and press C.O.M) and that part stays put instead.",
            "Example: make the hips the C.O.M. Now turning the waist turns the torso, arms and head over still legs.",
            "When you drag a part, the joints of its group that lie between it and the C.O.M turn too, so what is between rides along.",
            "#DDK (designated dynamic kinematics)",
            "You designate a leading point on a limb, a hand or a foot, and switch DDK on for that limb in its Limb Menu.",
            "In the editor: dragging the hand or foot makes the limb's joints above it follow, even in FK.",
            "In the world: an arm that carries a gun or tool, and that your aim clip moves, is aimed by its hand. The arm follows the hand a moment later, and the torso follows the arms.",
        }),
        ("The State Menu", new[]
        {
            "Right click a state on the right, then \"State Menu\".",
            "#At the top",
            "Every state and what it plays. Click one to switch to it.",
            "#Its own clip",
            "The clip the state normally plays. \"plays at speed\" makes it faster or slower (x0.1 to x4). Remove sends the state back to dynamic.",
            "#Its further clips",
            "Extra clips for the same state. Each one plays instead of the own clip while all its conditions are true:",
            "damage taken, at least: for example a limp once the mech has lost 40 % of its health.",
            "its speed, at least / at most: for example a different walk when it moves slowly.",
            "a joint's speed: pick a part, press \"Use the picked part\", and set how fast that joint must be turning.",
            "A condition left at \"any\" is ignored. If several clips qualify, the highest in the list plays. \"Up\" moves one higher.",
            "#Adding and editing",
            "Add a copy of the state's own clip, a blank one, another clip of this mech, or a saved clip.",
            "\"Edit\" shows that clip in the editor so you can change it. Pick the state again to go back to its own clip.",
        }),
        ("Custom States (tab)", new[]
        {
            "The Custom States tab holds states of your own for each mech and robot, beside the ones it has by itself (idle, walk, ...).",
            "#Making one",
            "Pick the mech on the left, press \"New custom state\" and type its name. It starts off.",
            "Its clip is made in Grid Rigging: the state is in the STATES list there. Pick it, then Custom: blank or Custom: from dynamic. It can play another of the mech's clips instead.",
            "#When it plays",
            "Every condition you set must hold: its own state at the time, its job, damage taken, its speed, a target (and how near), a pilot.",
            "\"Plays at least\" keeps it playing that long once it has begun.",
            "The list is tried from the top: the first state that is on and whose conditions hold plays. Move up and Move down set the order.",
            "#Its jobs",
            "Each switch of its program (Grid Programming) is left as programmed, or held on or off while the state plays.",
            "\"Runs\" picks a saved program (Grid Programming) for the state: while it plays, its switches are that program's (the mech's places and scripts stay its own), with the state's own switches set over them. Changed in Grid Programming, it runs as changed.",
            "With no clip it plays its usual animation; its jobs still count.",
            "#What it does",
            "\"Acts as\" makes the mech move as one of its own states while the custom state plays: walk, run, back or a strafe walk it that way, a turn turns it on the spot, fly lifts it to hover 4 m up, idle and parked hold it still. Its animation is that state's unless it has a clip. It needs a working Mecha Brain and no pilot aboard; its own AI rests meanwhile.",
            "#Its clips (the far right)",
            "The CLIPS column lists the mech's clips and the saved clips. Click one of the mech's clips to have the picked state play it (click again: its own clip). Click a saved clip to make it the state's own clip (its parts matched by name).",
            "#Regular grids",
            "A regular grid (picked in Grid Rigging) has custom states too. Its own state is read from how it moves: idle, walk (under 4 m/s), run, back, a strafe, a turn on the spot, fly (up against gravity). A custom state whose conditions hold (that state, its speed, someone seated) plays its clip on the grid's hinges, rotors and pistons by their own motors, looping. It never becomes an NPC for that.",
            "A regular grid's state can run a program too (Runs, and its switches): Attack enemies turns each gun on hinge and rotor arms onto the nearest hostile in its rounds' range (Defend the player: those within 60 m of you or of the grid); Weapon use fires once a gun points within 30 degrees (never through its own grids); Tool use runs its drills, grinders and welders. Turrets aim and fire by themselves, as on any grid.",
            "A regular grid with custom states is taken by itself once it is in the world: its states play without Grid Rigging having picked it.",
            "A Mecha Relay on a grid plays one of its custom states while the relay's sensor detects something, whatever the state's own conditions say (The Mecha Relay topic).",
        }),
        ("Conditions (Event Controller parameters)", new[]
        {
            "A job (Grid Programming) and a custom state (Custom States: WHEN IT PLAYS) can each have a Parameter: a condition as the game's Event Controller block has one, with the same parameters in the same order.",
            "#Setting one",
            "Pick a parameter in the Parameter dropdown (scroll with the mouse wheel; type letters while it is open to search, Backspace, Esc closes). None: no condition.",
            "When True / When False: it holds while the test is true, or while it is false.",
            "Comparison Mode and Compared value: the test, as the Event Controller's (yes/no ones: Equal To True; % ones in percent).",
            "Add Block picks one of the mech's own blocks the parameter reads, by its name: every block of that name on it is read. With more than one, Condition Mode And needs all of them, Or any. Grid parameters (Grid ...) read its main grid.",
            "#What it does",
            "A job with a condition runs only while it holds; with none it runs as before. A custom state's parameter must hold besides its other conditions.",
            "Conditions are kept with the program (its .jobs file, saved programs, Copy and Paste) and the custom state. They are read on the server, four times a second at most, by the game's own parameter code.",
            "A block named in it that isn't on the mech (or none it reads) means nothing to read: it doesn't hold. Weapon Shot and Blocks Added/Removed count for a second after they happen.",
        }),
        ("Posing it in the world", new[]
        {
            "\"Pose it in the world\" on the top bar closes the terminal. The real mech is now the picture, and the editor's panels sit round it.",
            "Look at a handle on the mech (the crosshair) and hold the left button to grab it. Move your view to drag it.",
            "The keys are the same as in the editor: {roll_left} and {roll_right} twist, Shift + wheel pushes and pulls, right click keeps a key (sub-keys are made in the editor: here Alt brings the cursor out).",
            "#The mouse cursor",
            "Press {w_cursor} to bring the mouse cursor out and click the panels. Press {w_cursor} or Escape to put it away again.",
            "While the cursor is out your view stands still and you cannot grab limbs.",
            "#Leaving",
            "{w_leave} leaves and you stay in the world. \"Back to the editor\" on the top bar opens the terminal on the editor again.",
            "GK mode, the live window and a joint's Block Options are only in the terminal's editor.",
        }),
        ("GK mode (gravity)", new[]
        {
            "GK (gravity kinematics) builds a real copy of the mech on the stage, on the game's physics: what isn't held falls and swings, and you can drag and throw it. Leaving GK removes the copy; the real mech isn't touched.",
            "Once it stands, the copy is switched on: its lights, screens and other blocks work as in the game. Its thrusters, gyroscopes, landing gears and connectors stay off (they would fly it, turn it or lock it to the floor by themselves; the Dampener stands in for its dampeners).",
            "#Holding and freezing",
            "Each part reads held or free in the parts list. A held part stays where it is; free parts swing and fall. While you drag or throw the copy, a held part hanging from a free one goes along with it, its joint kept where it is, and holds where it comes to rest. Frozen parts can't move at all. A docked module is held, grabbed and dragged with the part it is on.",
            "@Freeze Grid\tOn the GK row: every part frozen at once (on), or thawed (off).",
            "@{gk_hold} / {gk_hold_limb} / {gk_hold_all}\tHold or free the part / its limb / every hold back on.",
            "@{gk_hold_drag} / {gk_hold_drag_limb} / {gk_hold_drag_all}\tThe same while you drag a part (the view doesn't fly up meanwhile).",
            "@{gk_freeze} / {gk_freeze_limb} / {gk_freeze_all}\tFreeze or thaw the part / its limb / everything.",
            "#Dragging and throwing",
            "Left click a handle and drag. A held part moves with the held parts joined to it; let go gently and it stays, let go moving and it is thrown, landing and held again where it stops.",
            "With nothing held or frozen, the part you drag leads: it goes where the mouse goes and the rest of the mech follows on its joints. With something held, a free limb swings on its joints from there.",
            "@Ctrl + mouse wheel\tPush the held part away or pull it nearer.",
            "@R + mouse\tTurn the held part any way round, about the point you hold it by (sideways about the view's up, up and down about its sideways axis; its near side follows the mouse), as the Gravity Wave Gun turns what it holds. It stays where it is while R is held. Swim: the part alone turns, the rest trail.",
            "Nothing moves faster than the dragged part's drag speed: slow drag speed is slow motion.",
            "Loop Throw (GK row): a throw replays every Throw Loop Time seconds (0.5 to 30). Throw again to loop the new one; Start over or Loop Throw off ends it.",
            "#Clips in GK",
            "Play: each held part is set where the clip has it, on its own joint; each free part is moved along its own joint (a hinge's turn, a piston's slide) on the physics, carried by what it hangs from. Nothing is pulled off its joint. What runs into the floor or another part is pressed on gently, and a joint already pulled off is left to the physics until it is back on.",
            "While it plays, drag a limb's handle to pose that joint into the loop, held or free; the clip plays on. Drag the torso's handle to move the whole mech.",
            "Whole mech free: it stands and plays the clip on the physics, as it does in the world. It falls to the floor, can be thrown by its torso, and what it meets stops it.",
            "A regular grid's main grid is its torso here: drag it to move the whole grid, and Whole grid (the GK row) holds it or lets it fall.",
            "#Keeping it together",
            "The physics carries a joint only so far each step. So a drag, a turn, the dampener and the speed limits change a whole set of joined parts alike, never one part against its joint, and the game's own contacts land it on the floor. A drag that something hangs from by a free joint speeds up by at most half a metre a second each tick, so it follows instead of being thrown. A pose is set exactly, with every part off the physics until all are in place. Parts off the physics (held, frozen, placed) are set every tick, so none carries a leftover speed. A docked module is held on its part the way the game holds a connected connector: one rigid body with it to the physics, so nothing between them can be pulled apart.",
            "Clip (top bar, or {gk_clip}) records what the copy does: a key every tenth of a second. The angle bar and a joint's velocity turn the copy's joint through the physics: what hangs from it swings along with it.",
            "A rotor's ring in GK turns its joint round with the mouse, as the angle bar does: the part follows the ring smoothly, and what hangs from it swings along. A part on a hinge, rotor or piston under something held still is pulled only the ways its joints let it go, so it doesn't jam against them.",
            "Clicking a key (or another time) in GK leaves the copy where it stands: only its joints take that key's pose. Start over puts it back in the stage's middle.",
            "#The stage",
            "@Start over\tThe copy back at rest where it began.",
            "@Dampener\tThe game's dampeners on the copy, off to 4x (1x: as hard as its thrusters).",
            "@Drag strength\tRight of the status line: how hard a part you drag is brought to the mouse, 0.1x to 10x (1x: as before). Lower is slower and finer; higher follows the mouse closely, and above 1x it can pull what hangs from the part harder than the joints carry in a step. The drag speed still caps it.",
            "@Auto reset\tOn: a part pulled off its joint, a torn joint, or the copy under the floor or far off sets it back where it began. Off: it never sets itself back, so a throw plays out wherever it lands; Start over does (and builds it again if a joint has torn).",
            "@Speed limit\tOn: no faster than the world allows grids.",
            "@Floor\tTop bar, GK only: the floor (and the blocks built on it) on or off. A regular grid's floor lies just under its lowest point. Off: nothing stops the copy falling (set gravity to 0 g to float it). A copy 15 km from the stage is set back where it began; one under the floor when it comes back on is too.",
            "@Swim\tOn: drag any part and the rest trail after it on their joints, as if dragged through water (the copy is placed by the editor, off the physics: no gravity, no throws). The trailing parts keep out of each other: a part stops turning where it would go into another. The part you drag goes where you take it; it stops only where it would go deeper into a held or frozen part (those anchor the rest), never at the parts trailing after it. A docked module goes with the part it is on. Pistons keep their length. Off: the physics has it again where it is; a joint bent past its own limits snaps back to them.",
            "The floor is the game's own, sized to the copy (five times its height, or its footprint and a half, up to 160 m square), and the copy feels the game's wind where you stand. The picture draws the floor's edge and lines across it. The copy starts in the editor's pose as its joints can take it (each joint inside its block's limits), and a part the physics pulls off its joint is set back where GK began.",
            "#Building on the floor",
            "BLOCKS (under the parts list): < and > step through the game's 2.5 m light armor shapes. Click the shape's name to build with it (click it again to grab parts again). Turn and Tip turn it.",
            "@Left click\tPuts the shape where its green outline shows (red: no room). A drag turns the view.",
            "@Right click a block\tTakes it away (its orange outline). The floor itself never goes.",
            "@Clear blocks\tTakes them all away. Your blocks stay for this world's session: GK brings them back on its floor.",
        }),
        ("Top bar, saved clips, your own animations", new[]
        {
            "#Brightness, Background and the camera",
            "@Brightness\tHow bright the stage's picture is (100%: as the game shows it). The stage's black backdrop no longer brightens it the way a dark room does. Right click or Ctrl + click it to type a value.",
            "@Camera speed\tTop bar, beside Background (and Floor in GK): how fast the view's keys fly and roll it, 5% to 300% (100%: as before). Right click or Ctrl + click it to type a value.",
            "@Orbit Cam\tOn: dragging on empty space (or right-dragging) turns the view about the place it looks at, and the wheel zooms. Off: it turns where it stands, as the game's spectator camera does, and the wheel moves it forward and back; {cam_fwd}, {cam_left}, {cam_back}, {cam_right}, {cam_up}, {cam_down} fly it either way.",
            "@Background\tOn: the stage's dark walls, its light setting and the ground's lines (the square under a mech in FK and IK, the floor's lines in GK; drawn in the scene, so a grid standing in front of them hides them). Off: the grid floats in space as the game shows it, with the world's sky and sun and no lines. The stage is kept clear of asteroids, and in GK nothing is spawned within 20 km of it.",
            "#In world: on / off",
            "On: the real mech holds the pose you edit, and Play on mech works. Off: everything stays in the editor.",
            "#Live window",
            "A small window showing what the real mech is doing right now.",
            "#BP: on / off",
            "On: what you edit belongs to the blueprint, so every mech of that design plays it.",
            "Off: this one mech gets animations of its own. \"Unique Animations\" lists the mechs that have their own.",
            "#Blueprints / Grids in the world",
            "Two lists to choose what to edit: a saved design, or a mech standing in the world. \"Add the grid I look at\" and \"Add this terminal's grid\" add one.",
            "#Saved clips",
            "\"Save clip\" keeps the clip in a library shared by all your mechs. Click a saved clip to use it for the picked state, or drag it onto a limb or a state. Right click a saved clip to rename or delete it.",
            "#Undo",
            "{undo} and {redo}, or the Undo and Redo buttons. A clip that plays keeps playing.",
        }),
        ("Blueprints into NPCs, NPC Spawner", new[]
        {
            "#Making a mech (the Mech Creator)",
            "Build a torso with limbs on hinges, rotors or pistons, a battery, and a cockpit if you want to drive it. Limbs are found by shape; names make it exact (Naming parts).",
            "Name its main grid \"NPC: <name>\" and power it: it flies together and stands up. Up to 4 legs and 1 arm a side; no legs makes a robot (wheels, tracks, hover or tower).",
            "Its design is saved: a pasted blueprint of it assembles and stands up too. Saved with the world, it is held until the ground loads, then stands up again.",
            "Y switches it off (an ordinary grid to build on, batteries off); on again, it reassembles with your changes.",
            "Driving: WASD walks, Shift runs, mouse aims, left mouse fires, Space lifts off (with thrusters), P parks.",
            "#NPC Spawner (Automation)",
            "A timer block that spawns what its name says on top of itself each time it fires: \"NPC Spawner: 2x Rifleman, My Mech\". Hostile unless the name says ally.",
            "\"weapon: <name>\" arms them (\"A / B\" picks one, \"random\" any); names are in \"npc weapons.txt\" in the plugin's data folder.",
            "Or pick in its control panel: Blueprint (a mech or robot design, or one of your blueprints as a ship), Game NPC (then the weapon to give it) and Side. The picks are written into its name.",
            "Named after a saved blueprint (\"NPC Spawner: My Fighter\"), it brings that ship in hostile from 2 km. It needs a cockpit, thrusters and weapons, circles you in its weapons' reach and leaves if you stay out of it.",
        }),
        ("Naming parts (optional)", new[]
        {
            "Optional: unnamed builds are worked out from their shape; a name always wins.",
            "#Where a name goes",
            "On the limb's grid, or on its hinge, rotor or piston (the block's name wins). Unnamed parts below a named one follow it.",
            "#The words",
            "@Head\tHead, Neck.",
            "@Legs\tLeg, Thigh, Shin, Knee, Ankle, Foot, Feet, Hip, Calf.",
            "@Arms\tArm, Shoulder, Elbow, Forearm, Hand, Wrist.",
            "@No limb (rides along)\tWaist, Torso, Body, Spine, Chest, Pelvis, Hips, Trunk.",
            "Whole words only (Armor isn't an arm); they may run together (LeftLeg2). Rotor/Hinge/Piston Head mean nothing.",
            "#Sides and numbers",
            "Left or Right gives the side (else where it hangs). Legs: Left Leg 1-4, Right Leg 1-4 (unnumbered: front to back); a fifth rides along. One arm a side; extras ride along.",
            "An arm bends at the joint named Elbow (else its second joint). A landing gear or magnet at a limb's end is its hand or foot.",
            "#Found by shape",
            "Legs reach the ground from under the torso; arms hang off a side with two joints or a gun, tool or gear; the head sits on top (the cockpit's chain). Anything else rides along: doors, hatches, turrets.",
            "It stands as its cockpit faces; a body built level with its legs under it stays level. The parts list in the rig editor shows what each part was taken for.",
        }),
        ("The Mecha Brain", new[]
        {
            "A 0.5 m block (Automation > Mecha Brain), powered and switched on, anywhere on your mech or robot.",
            "@With one\tIt acts on its own: walks, aims and fires like the game's NPCs, follows you, takes Command Pad orders and runs its program.",
            "@Without one\tIt stands by; only a pilot moves it. Its program waits for a working brain (Grid Programming says why one isn't working).",
            "Hostile mechs need none. A pilot always takes over; leaving the seat, it goes back to its program (or stands by without a brain).",
            "#Programs (Grid Programming tab)",
            "A program is the mech's switches: what it may use, which jobs it does. Copy / Paste carry them; Save as new keeps one by name (Saved programs: click to give, right click to rename, replace or delete).",
            "@Melee weapons\tOn (as new): its Energy Blades swing at a target in their reach; one with no gun walks up to it. Off: it never swings them (its tools go by Tool use).",
            "Programs can be made with no mech about: New program, under SAVED PROGRAMS on the right. Click a saved program there to set its switches; Rename, Delete, and Make it a design's default (new ones of that design begin with it). A custom state runs one (Custom States: Runs).",
            "Left, BLOCKS: the picked mech's grids and their blocks, as the Control Panel lists them. Search Blocks filters them (click it and type; Enter ends it), a grid's row folds it. Click a block, then Rename (or right click it) and type its new name.",
            "@Parameter\tA job's condition: click it for the blocks on the mech (or the grid itself), pick one, then pick what it is tested for. Below: When True / False, the comparison and value, and more blocks to read.",
        }),
        ("The Mecha Relay", new[]
        {
            "A sensor block (Automation > Mecha Relay): the game's Sensor, with two menus of its own at the top of its control panel.",
            "@Program\tA saved program (Grid Programming) its grid runs while the relay detects something.",
            "@State\tA custom state its grid plays while the relay detects something, whatever the state's own conditions say. The grid's own states are listed first. Picking another grid's state copies it onto this grid (switched off, so only the relay plays it), its clip fitted to this grid's parts by their names.",
            "#When",
            "The sensor's own settings, under the menus, set where it looks and what it reacts to (players, grids, enemies, friends and so on).",
            "While something is detected, its grid has the relay's program and state. When nothing is, the grid has its own again.",
            "It must be built, switched on and powered. With more than one relay on a grid, the first that detects something wins.",
            "#Which grids",
            "Mechs and robots: the relay's program sets their switches (their places and scripts stay their own). They still need a working Mecha Brain to act by themselves.",
            "Regular grids: taken by themselves, no editor needed. Their hinges, rotors and pistons play the state's clip; the program's weapons, tools, attack and defend run as a custom state's do. A grid with no hinge, rotor or piston can't: the relay's panel says so.",
            "The picks are kept in the relay's name ([program: ...] [state: ...]), so blueprints and copies keep them. They can be typed there too.",
        }),
        ("The Signal Jammer", new[]
        {
            "A small antenna that jams (Automation > Signal Jammer): the game's small antenna, renamed.",
            "#Naming its targets",
            "Type the grids to jam in its name: \"Signal Jammer: Pirate Frigate, Raider 2\" (the names after the colon, commas between). A name of its own with no colon is a target by itself.",
            "#What it does",
            "While it is built, switched on and powered, and within an antenna's range on one of those grids, that antenna is switched off. Only antennas, and only on grids hostile to the jammer's owner: nothing else on them is touched, and nothing else in its range.",
            "A jammed antenna has [jammed] after its name. Once no jammer holds it (out of its range, switched off, or the jammer gone), it is switched back on and its name put back. One that was off already is left alone.",
        }),
        ("Grenade weapons", new[]
        {
            "Both fire the game's frag grenades: load them with frags (by hand or through conveyors).",
            "#Grenade Launcher Turret",
            "A rocket turret with a rotary grenade launcher head. It throws a frag far, in an arc it aims for itself. A grenade's fuse (3 s) starts only when it hits something, or after 120 s of flight.",
            "#Mine Layer",
            "A 2.5 m fixed weapon (fire it from the ship's hotbar). Each shot drops six mines in a spread, like a shotgun; it uses up to five more frags for them from its inventory and conveyors. They fall in gravity and settle on the ground, and in space they slow to a stop and float.",
            "A mine goes off at once when a grid touches it (in the air or on the ground), or a character does. The ground, other mines and the ship that dropped it never set it off.",
            "A grenade's blast hurts whatever is near it, your own ship too.",
        }),
        ("Guided Rocket Launcher", new[]
        {
            "The game's rocket launcher, with rockets you can steer. Without Ctrl they fly straight, as the game's do.",
            "Hold Ctrl while one flies and it turns onto your crosshair, until its range runs out. Let go and it flies straight on from there. The shot camera (Ctrl + fire) leaves these rockets alone.",
        }),
        ("Orbital API (relays, beacons, warps)", new[]
        {
            "Call your ships' guns, teleport and warp grids from the ground.",
            "#Setting up",
            "Name any antenna of yours \"Orbital Relay\". On that ship, put turrets (any, the game's or a mod's) into block groups named \"Salvo Group 1\", \"Salvo Group 2\" and \"Salvo Group 3\".",
            "Relays chain: two relays are linked when either one's range reaches the other. Stand in range of any relay and you reach every ship linked to it.",
            "#Beacons (make them at a Gearforge, Consumables; put one on your hotbar and use it to throw it)",
            "Salvo Beacon 1 / 2 / 3: that group's turrets fire at the area round the beacon for 3 s. Salvos hit you too: throw far.",
            "Planet Buster Beacon: every turret in the Salvo Groups fires everything it holds.",
            "Teleport Beacon: stand still for 5 s and you are teleported onto a Teleporter block on a relay ship. Move and it blows up on you.",
            "Turret Warp Beacon: a turret built on a Turret Teleporter on a relay ship warps to the beacon, fights for 60 s, then warps back.",
            "#Grid Warp Remote (a hand tool)",
            "Place a Grid Warper (0.5 m, Automation > Grid Warp) on a ship or mech. Make the remote and its Grid Warp Charges at a Gearforge (Grid Robotics tab).",
            "Its screen lists your grids with a Grid Warper (hold Alt for the cursor to pick from it; right click picks the next, R lists them). A charge is two shots: the first marks where it comes (where you look, within 300 m), the second warps it there. A powered mech stands up there.",
            "Any other grid also goes through the portals part by part: its grids are drawn into a portal at its Grid Warper and come out of one over the landing spot, slower as it is bigger. One locked to something, or carrying a mech, moves whole.",
            "The Mech Command Pad and the Grid Remote work the same way: hold Alt to pick an order or a grid on the screen; the first shot picks the mech or grid, the second gives the order or takes its controls. Their two rounds cost nothing.",
            "A powered mech of yours goes through a portal: one opens in front of it, its parts come off and are drawn in one after another, the torso last; then a portal opens where it goes and puts them out again, the torso first, welded together with lightning as they float in. A mech you sit in warps at once. A ship warped takes a mech parked on it along.",
            "The grid must be inside the range of a relay linked to the one you are in.",
            "#Ore through the relays",
            "Working ore detectors on ships linked to your relays keep searching; their finds show on your HUD as ore markers marked (relay).",
        }),
        ("Gravity Waves (gun and tractor turret)", new[]
        {
            "The Gravity Wave Gun and the Tractor Beam Turret. Make them at a Gearforge, in the Gravity Waves tab.",
            "#Gravity Wave Gun (hand tool)",
            "Left click grabs a loose grid within 40 m: up to 70 t in 1 g, up to 2,200 t in zero g.",
            "Hold right click to steer what you hold: W / S push and pull, A / D turn, Q / E roll.",
            "Hold Shift and move the mouse to turn it any way (your view stays still).",
            "It will not take a mech that is powered on.",
            "Ctrl while it holds a grid: one of the grid's connectors and a free connector near it (6 m, facing each other, the same size) are lined up and connected. The gun lets go. Holding nothing and looking at a connected connector (within 15 m), Ctrl disconnects it. Neither needs power: a connector only has to be built and switched on (the game's own Start Aligning and Disconnect want power).",
            "#Tractor Beam Turret",
            "Grabs grids up to 150 m away and 25,000 t, and keeps holding when you leave its controls.",
            "At its controls: hold right click and move the mouse to turn what it holds; Shift + W / S moves it nearer or farther.",
            "#Ship Gravity Wave Gun",
            "A 2 m ship tool (100 m reach). Mechs with one haul freight with it: the Command Pad's Haul Freight and Drop Freight.",
        }),
        ("Tank treads", new[]
        {
            "Tank Track pieces are wheels with a tread running round them (the build menu: Tank Track).",
            "#Building",
            "Place the pieces in a row along each side of a vehicle, as wheels are placed. Pieces near each other (up to about 2.75 m wheel to wheel) join into one track: its tread wraps round all their wheels, up and down where pieces sit higher or lower.",
            "A piece on its own runs its tread round its own wheel.",
            "Armour plates (skirts) cover the top of the tread. They follow the wheels and take the block's paint.",
            "#Driving",
            "Drive it from a cockpit or seat as any wheeled vehicle: W and S go forward and back, and the tread's links move with the wheels.",
            "A and D turn it on the spot as a tank turns, up to about 46 degrees a second.",
            "Its control panel has a wheel's settings (strength, speed limit and so on). Top speed: about 40 m/s.",
            "#features.ini",
            "tank_treads=off: the pieces drive as plain wheels. The tread doesn't move, and A and D steer as wheels do.",
        }),
        ("Future Tech extras", new[]
        {
            "Future Tech (the Weapons & Tools mod) works by itself. With this plugin its turrets and guns get extras; each can be switched off in features.ini (%APPDATA%\\SpaceEngineers2\\GridRobotics).",
            "#What the plugin adds",
            "Light menus colour a turret's glowing moving parts and its shots (the next topic). Any mod's turrets whose light lists their moving parts take part.",
            "Shells marked to fall drop under gravity, and their turrets aim for the arc, even over hills (Bullet drop).",
            "Camera Turret and Pilot Camera: at their controls the ship's hotbar shows and its number keys work (the game hides it at every turret's controls).",
            "#features.ini",
            "future_tech switches all of them; light_menus, camera_hotbar, artillery_arcs and indirect_fire each one. Without them Future Tech's blocks still work, as plain ones.",
        }),
        ("Light menus: shot and glow colours", new[]
        {
            "A turret or gun's light menu (its colour, in its control panel) colours more than its light.",
            "#Its moving parts",
            "The glowing parts that turn or spin on it (its head, barrels, oculus) glow in that colour while it works; switched off, they look as they are.",
            "#Its shots",
            "Its muzzle flash, tracers, flying rounds, hits and blasts take that colour (effects that come in a white copy: Future Tech's do; the game's own sparks and smoke keep theirs).",
            "A ship welder's beam takes its light's colour; a warhead's blast takes the colour it had when it was armed.",
        }),
        ("Bullet drop: arcs and indirect fire", new[]
        {
            "Future Tech's artillery rounds fall under gravity: the Plasma Artillery, the Fixed Artillery Cannons, the 10, 15 and 20 m ship turrets and the Hand Plasma Cannon.",
            "#In flight",
            "A round flies straight for the first half of its range, then drops along an arc, pulled five times as hard as gravity pulls there (artillery_gravity in tuning.ini). In zero gravity it flies straight. It bursts in the air once it has flown far enough.",
            "#Aiming",
            "Their turrets aim for the arc by themselves, leading the target and their own ship's motion. At their controls, a shot is bent onto what the crosshair is on, along the arc.",
            "#Indirect fire",
            "Those turrets lob their shells over hills at targets they can't see in a straight line, when an arc can reach them.",
            "Without the plugin these rounds fly straight, like any other.",
        }),
        ("Mechs, robots and regular grids", new[]
        {
            "\"It is a\" on the left sets what the grid is, with one click, at once: a mech or robot in the world powers down and stands up again as the new one by itself (not while it flies); a regular grid made a mech or robot is named \"NPC:\" and switched on; a saved design's next one built or spawned is the new one.",
            "Mech: walks on its legs, or flies. Robot: moves the same way, and may also roll on wheels or tracks, or stand as a tower.",
            "Regular grid: an ordinary grid. Its hinges, rotors and pistons are animated by hand with their own motors. Its STATES are how it moves (idle, walk, run, back, the strafes, the turns, fly: read from its motion) and its custom states (the Custom States tab); each plays one of its clips, which are listed under them (CLIPS). Right click a state to give it the clip open now, or none, or to add a custom state.",
            "#How parts get their names",
            "Head, arms and legs are found from the mech's shape.",
            "To say otherwise, name the part's grid, or its hinge or rotor block, in the grid's control panel: \"Left Leg\", \"Right Knee\", \"Left Arm\", \"Head\", \"Waist\".",
            "#Pistons and other mechanical blocks",
            "A piston on a mech slides instead of turning. Its value is in metres, within the piston's own travel when the design was read with its block. In GK its part is held or freed as a hinge's is ({gk_hold}), it is locked where it is while its part flies with what is held, and its moves go into the clip.",
            "Grids of a blueprint no hinge, rotor or piston reaches (docked by a connector, on a landing gear, lying in it) are docked parts: they ride on the part they are docked to or nearest and aren't posed; what hangs from them by joints is. In GK they hang on their part by a fixed joint of the physics: they land on the floor and its blocks, and pass through the rest of the copy (they would push it apart where they touch it as built); its motors (pistons too) are limp.",
            "#Landing gears and connectors",
            "Its feet lock only when you park it with P in its cockpit: one of its feet's landing gears locks onto what it stands on. One at a time: never two at once. Nothing else locks them, except that a destroyed mech's wreck locks one foot where it falls. The pad's Stay and standing by without a Mecha Brain don't lock its feet.",
            "Parked on a ship, it rides along, inert, every part of it kept in its place on the ship until you unpark it (P again).",
            "Standing on a ship that moves (flying, turning), it locks one foot and rides along by itself, parked or not, and walks again once the ship has been still for two seconds. Never while someone is at its controls. Its feet lock at no other time but P's (and a wreck's).",
            "Parked with P and no foot locked, with one of its connectors in reach of a free connector of yours (3 m, the two facing each other), it slides onto it, docks and rides along the same way.",
            "Gathering, it docks at its drop-off to unload if a free connector of yours is within 40 m of it and about as high as its own. Otherwise it unloads into containers within 15 m.",
            "#Losing its legs",
            "A mech with all its legs shot off is handed to the game's physics: its torso falls and lies as it lands. Its arms and head still aim, and its clips still play.",
            "#Walking steps",
            "A two-legged mech strides with its puppet's own steps. They are learned as it walks straight and kept for every mech, in the next world too.",
        }),
    };

    public InfoTab()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch; VerticalAlignment = VerticalAlignment.Stretch;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("340,*") };
        // (its title at the top, its note and Page buttons at the foot, the topics between them scrolling with the wheel
        // when they are more than the panel holds)
        var left = new DockPanel();
        var head = new StackPanel();
        head.Children.Add(new TextBlock { Text = "HOW THE EDITOR WORKS", FontSize = 17, FontWeight = FontWeight.Bold, Foreground = _fg, Margin = new Thickness(4, 0, 0, 4) });
        head.Children.Add(new TextBlock { Text = "Pick a topic.", FontSize = 13, Foreground = _dim, Margin = new Thickness(4, 0, 0, 8) });
        DockPanel.SetDock(head, Dock.Top); left.Children.Add(head);
        var foot = new StackPanel();
        DockPanel.SetDock(foot, Dock.Bottom); left.Children.Add(foot);
        var list = new StackPanel();
        for (int i = 0; i < Topics.Length; i++)
        {
            int at = i;
            var b = new Border
            {
                // (tighter than before: the list holds every topic, the Page buttons under it)
                Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(10, 3), Margin = new Thickness(2, 1),
                Child = new TextBlock { Text = Topics[i].Title, Foreground = _fg, FontSize = 15, TextWrapping = TextWrapping.Wrap },
            };
            b.PointerPressed += (_, e) => { e.Handled = true; try { Show(at); } catch (Exception ex) { ModLog.Error("rig info: a topic", ex); } };
            list.Children.Add(b);
            _topics.Add((Topics[i].Title, b));
        }
        left.Children.Add(new ScrollColumn(list));   // (last: it fills what is left)
        foot.Children.Add(new TextBlock { Text = "Every key and click: the Hotkeys topic. Keys are changed in the Hotkeys tab.", FontSize = 13, Foreground = _dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 10, 0, 0) });
        var leftBack = new Border { Background = _bg, Padding = new Thickness(12), Child = left };
        Grid.SetColumn(leftBack, 0); grid.Children.Add(leftBack);
        foot.Children.Add(Row2(Small("Page up", () => ScrollBy(-0.8)), Small("Page down", () => ScrollBy(0.8))));
        _more = new TextBlock { Text = "", FontSize = 13, Foreground = _head, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 4, 0, 0) };
        foot.Children.Add(_more);
        _pageHost.Children.Add(_page);
        var rightBack = new Border { Background = _bg, Padding = new Thickness(26, 16, 26, 16), Margin = new Thickness(8, 0, 0, 0), Child = _pageHost };
        rightBack.PointerWheelChanged += (_, e) => { e.Handled = true; try { ScrollBy(-e.Delta.Y * 0.18); } catch { } };
        _pageHost.SizeChanged += (_, _) => { try { Place(); } catch { } };
        _page.SizeChanged += (_, _) => { try { Place(); } catch { } };
        Grid.SetColumn(rightBack, 1); grid.Children.Add(rightBack);
        Child = grid;
        Show(0);
    }

    Border Small(string text, Action click)
    {
        var b = new Border { Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(10, 4), Margin = new Thickness(2, 10, 2, 2), Child = new TextBlock { Text = text, Foreground = _fg, FontSize = 14 } };
        b.PointerPressed += (_, e) => { e.Handled = true; try { click(); } catch (Exception ex) { ModLog.Error("rig info: " + text, ex); } };
        return b;
    }

    static StackPanel Row2(params Control[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in items) p.Children.Add(c);
        return p;
    }

    /// <summary>The page moved by so many of its window's heights (the mouse wheel, Page up / Page down).</summary>
    void ScrollBy(double pages) { _scroll += pages * Math.Max(100, _pageHost.Bounds.Height); Place(); }

    void Place()
    {
        double w = _pageHost.Bounds.Width, h = _pageHost.Bounds.Height;
        if (w > 10 && Math.Abs(_page.Width - w) > 0.5) _page.Width = w;
        double max = Math.Max(0, _page.Bounds.Height - h);
        _scroll = Math.Clamp(_scroll, 0, max);
        Canvas.SetTop(_page, -_scroll);
        string more = max < 1 ? "" : _scroll < max - 1 ? "More below: mouse wheel, or Page down." : "The end of this topic.";
        if (_more != null && _more.Text != more) _more.Text = more;
    }

    void Show(int at)
    {
        _scroll = 0;
        _at = Math.Clamp(at, 0, Topics.Length - 1);
        for (int i = 0; i < _topics.Count; i++) _topics[i].Button.Background = i == _at ? _btnOn : _btn;
        _page.Children.Clear();
        var (title, lines) = Topics[_at];
        if (title == "Hotkeys") lines = RigHotkeys.InfoLines();   // (the keys as they are set now)
        _page.Children.Add(new TextBlock { Text = title, FontSize = 24, FontWeight = FontWeight.Bold, Foreground = _fg, Margin = new Thickness(0, 0, 0, 8) });
        foreach (var raw in lines)
        {
            var line = RigHotkeys.Fill(raw);   // ({hotkey id}: that key as it is set now)
            if (line.StartsWith("#", StringComparison.Ordinal))
                _page.Children.Add(new TextBlock { Text = line[1..], FontSize = 17, FontWeight = FontWeight.Bold, Foreground = _head, Margin = new Thickness(0, 12, 0, 3) });
            else if (line.StartsWith("@", StringComparison.Ordinal))
            {
                // a key (or a short name) and what it does, side by side as a table
                int cut = line.IndexOf('\t');
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("300,*"), MaxWidth = 1250, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 3, 0, 3) };
                var k = new TextBlock { Text = cut > 0 ? line[1..cut] : line[1..], FontSize = 16, FontWeight = FontWeight.Bold, Foreground = _key, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 14, 0) };
                var w = new TextBlock { Text = cut > 0 ? line[(cut + 1)..] : "", FontSize = 16, Foreground = _fg, TextWrapping = TextWrapping.Wrap, LineHeight = 23 };
                Grid.SetColumn(k, 0); Grid.SetColumn(w, 1);
                row.Children.Add(k); row.Children.Add(w);
                _page.Children.Add(row);
            }
            else
                _page.Children.Add(new TextBlock { Text = line, FontSize = 16, Foreground = _fg, TextWrapping = TextWrapping.Wrap, MaxWidth = 1250, HorizontalAlignment = HorizontalAlignment.Left, LineHeight = 23, Margin = new Thickness(0, 2, 0, 2) });
        }
    }
}
