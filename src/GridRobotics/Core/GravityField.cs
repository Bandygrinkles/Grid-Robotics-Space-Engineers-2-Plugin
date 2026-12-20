using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Gravity;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Mathematics;

namespace GridRobotics.Core;

/// <summary>
/// Gravity at a point: every gravity field's pull there, summed (the planets', any gravity generator's). The game's own
/// lookup (IGravitySystem.GetGravityAtPoint) takes a probe entity already in a field and reads its list of fields; this
/// needs none. A session's fields are listed every 2 s. On a session's own thread (its update), not in the game's jobs.
/// A field pulls only while it's on and only inside its reach, as the game's own trigger area has it (the pull formula
/// alone never reaches zero, so shells fell in space): a sphere of AffectDistance for spherical fields (planets), else
/// a box of half-size AffectDistance turned with the generator.
/// </summary>
public static class GravityField
{
    static readonly Dictionary<Session, (GravityGeneratorComponent[] Fields, long At)> Fields = new(ReferenceEqualityComparer.Instance);

    public static Vector3 At(Session s, Vector3D p)
    {
        var sum = Vector3.Zero;
        foreach (var f in List(s)) if (!GridRobotics.Game.EnergyShield.IsShieldGenerator(f)) sum += Pull(f, p);   // (a shield's strength is no pull)
        return sum;
    }

    /// <summary>The centre of the planet (spherical field) nearest a point, at any distance, or null.</summary>
    public static Vector3D? NearestSphere(Session s, Vector3D p)
    {
        Vector3D? best = null;
        double nearest = double.MaxValue;
        foreach (var f in List(s))
        {
            if (f.GravityShape != GravityShapeType.Spherical || f.GravitationalAcceleration == 0f || GridRobotics.Game.EnergyShield.IsShieldGenerator(f) || !Where(f, out var frame)) continue;   // (a sphere that pulls nothing isn't a planet; nor is an Energy Shield, whose strength is no pull)
            double d = (p - frame.Position).LengthSquared();
            if (d < nearest) { nearest = d; best = frame.Position; }
        }
        return best;
    }

    static GravityGeneratorComponent[] List(Session s)
    {
        if (s == null) return Array.Empty<GravityGeneratorComponent>();
        lock (Fields)
        {
            long now = Environment.TickCount64;
            if (!Fields.TryGetValue(s, out var known) || now >= known.At)
            {
                if (Fields.Count > 8) Fields.Clear();   // (old sessions: the world closed)
                known = (s.GetEntitiesOfType<GravityGeneratorComponent>().Select(e => e.TryGet<GravityGeneratorComponent>()).Where(c => c != null).ToArray(), now + 2000);
                Fields[s] = known;
            }
            return known.Fields;
        }
    }

    /// <summary>Where a field's generator is, or false once it's gone (removed in the 2 s it stays listed): checked first,
    /// since reading a gone entity throws, ~175 ms each in SE2.</summary>
    static bool Where(GravityGeneratorComponent f, out WorldTransform frame)
    {
        frame = default;
        var e = f?.Entity;
        var scene = e?.Scene;
        if (scene == null || !Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(e) || !scene.IsEntityAlive(e.DEntity)) return false;
        try { frame = e.Data.GetWorldTransform(); return true; }
        catch { return false; }
    }

    static AccessTools.FieldRef<GeneratorBaseComponent, object> _area;
    static bool _noArea;

    /// <summary>One field's pull at a point: zero while it's off or when the point is outside its reach.</summary>
    public static Vector3 Pull(GravityGeneratorComponent f, Vector3D p)
    {
        try
        {
            if (!_noArea)
            {
                try { _area ??= AccessTools.FieldRefAccess<GeneratorBaseComponent, object>("_effectArea"); }
                catch { _noArea = true; }
                if (_area != null && _area(f) == null) return Vector3.Zero;   // (not working: the game gives it no area)
            }
            if (!Where(f, out var frame)) return Vector3.Zero;
            float reach = f.AffectDistance;
            var d = p - frame.Position;
            if (f.GravityShape == GravityShapeType.Spherical)
            {
                if (d.LengthSquared() > (double)reach * reach) return Vector3.Zero;
            }
            else
            {
                var local = Quaternion.Conjugate(frame.Orientation) * (Vector3)d;
                if (Math.Abs(local.X) > reach || Math.Abs(local.Y) > reach || Math.Abs(local.Z) > reach) return Vector3.Zero;
            }
            return f.GetGravityAtPoint(p).GravitySum;
        }
        catch { return Vector3.Zero; }
    }
}
