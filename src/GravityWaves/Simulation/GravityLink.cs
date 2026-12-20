// Gravity Waves: what the client side and the server side of the Gravity Wave Gun hand each other. In single player
// (and for a host playing) both sides run in one game process, so they share these fields.
using System;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace GridRobotics.Gravity;

/// <summary>What the client and the server sides of the Gravity Wave Gun hand each other (one game process).</summary>
public static class GravityLink
{
    /// <summary>Guards the view, the muzzle and the keys (written on the client's thread, read on the server's).</summary>
    public static readonly object Gate = new();

    /// <summary>The client's session (its 3D UI's), its player's character, and whether the gun is in its hand.</summary>
    public static Session ClientSession;
    public static Entity ClientCharacter;
    public static bool ClientGunInHand;

    /// <summary>The view the hold follows (client, each frame): the camera's in first person, the gun's barrel's in
    /// third person (turning the camera round the engineer doesn't swing what it holds).</summary>
    public static Vector3D ViewFrom;
    public static Vector3 ViewForward, ViewUp, ViewRight;
    public static long ViewAt;

    /// <summary>Where the beam leaves the gun in hand (client, each frame it is in hand).</summary>
    public static Vector3D Muzzle;
    public static long MuzzleAt;

    /// <summary>The steering keys (client, while right click is held with a grid held): the character's ControlData's
    /// movement and roll, and sprint (Shift).</summary>
    public static Vector3 Move;
    public static float Roll;
    public static bool Shift;
    public static long KeysAt;

    /// <summary>Shift held while the gun holds a grid (Grid Robotics): the mouse's look since the server last turned the
    /// grid by it (client: GravityGun.Hush adds it; server: GravityGun.LookTurn takes it), and when it last came.</summary>
    public static float LookX, LookY;
    public static long LookAt;

    /// <summary>Why the gun won't take a grid, else null (Grid Robotics: a grid mech's body while it is powered on; powered
    /// down it is an ordinary grid again). Asked for each grid jointed to the one shot.</summary>
    public static Func<Entity, string> Refuses;

    /// <summary>The gun's keys steering what a Tractor Beam Turret holds (server, each frame they do: TractorTurret.Assist),
    /// and where that grid is (its centre: the gun's beam runs to it).</summary>
    public static long AssistAt;
    public static Vector3D AssistTo;

    /// <summary>The hold (server): whether a grid is held, its name (the client finds its own copy of the grid by it),
    /// where the beam grips it (in the grid's own axes) and when that was found, and when the server last read the gun
    /// aimed down its sights (right click: steering).</summary>
    public static volatile bool Holding;
    public static string HeldName;
    public static Vector3D HeldCentre;   // the held grid's centre (server, each frame): the client finds its copy of the grid by it
    public static int HoldId;   // one more each time a grid is taken (the client looks for its copy of each new hold)
    public static long HeldAt;
    public static Vector3 GripLocal;
    public static bool GripFound;
    public static long GripAt;
    public static long ServerAimedAt;

    /// <summary>A shot's flash (server -> client): 1 a shot at nothing (the beam into the air), 2 a refused one (red, to
    /// the grid it hit: too heavy, piloted), and when, and where it hit.</summary>
    public static int FlashKind;
    public static long FlashAt;
    public static Vector3D FlashTo;

    /// <summary>The time, in milliseconds since the PC started (never near 0, so unset times read as long ago).</summary>
    public static long Now => System.Diagnostics.Stopwatch.GetTimestamp() * 1000 / System.Diagnostics.Stopwatch.Frequency;

    /// <summary>Is this entity in the client's scene (else the server's)? False until the client's session is known.</summary>
    public static bool IsClient(Entity entity)
    {
        Session client = ClientSession;
        return client != null && entity.GetSession() == client;
    }

    /// <summary>An entity's name in the log without its number ("89:1 f7a663bd-..." is "f7a663bd-..."). Not a grid's own:
    /// grids built from one source share it, so grids are found by where they are.</summary>
    public static string NameOf(Entity entity)
    {
        string name = entity?.ToString() ?? "";
        int space = name.IndexOf(' ');
        return space >= 0 ? name[(space + 1)..] : name;
    }
}


/// <summary>The Tractor Beam Turret's extra controls (Grid Robotics): at a turret's controls a mod's scripts get only its
/// aim, fire, reload and release, so the plugin reads the keys (Game/TractorInput.cs) and hands them over here. One
/// player at a time (single player: both sides in one process).</summary>
public static class TractorControls
{
    public static readonly object Gate = new();

    /// <summary>The turret whose controls they are: where its block stands.</summary>
    public static Vector3D BlockAt;

    /// <summary>Right click held: the mouse's turn since the turret last read it (its aim's yaw and pitch, as the turret
    /// would have turned), for the held grid instead.</summary>
    public static float LookX, LookY;

    /// <summary>Shift + W: +1, Shift + S: -1 (else 0).</summary>
    public static float Slide;

    /// <summary>When the plugin last wrote them (GravityLink.Now).</summary>
    public static long At;

    /// <summary>Does the Tractor Beam Turret whose block stands here hold a grid?</summary>
    public static bool Holds(Vector3D blockAt) => TractorTurret.StateAt(blockAt, out TractorTurret.State s) && s.Holding;
}
