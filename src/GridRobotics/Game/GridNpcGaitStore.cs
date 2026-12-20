using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The puppet's steps, kept. A two-legged body strides with its puppet NPC's own cycle (walk, run, sprint, a step to each
/// side), learned as the puppet moves steadily straight ahead (RecordGait); until one was learned its legs followed the
/// puppet as it moved that moment, a third of a second behind (the smoothing a big body's limbs get), which flattened a
/// run's stride to well under half: tip-toeing. A short piloted walk, steered with the mouse, never held straight long
/// enough to learn one.
///
/// So what is learned is kept for every body: the puppet is the same one under all of them. Each cycle goes into a store
/// shared by all bodies and saved beside the designs (puppet-gaits.json); a body with none of its own yet strides with
/// the store's from its first step, in this world and the next. (Its pace is kept for a person-sized body and scaled to
/// each body's legs.)
/// </summary>
public static partial class GridNpc
{
    const int GaitSlots = 5;   // walk, run, sprint, a step to its left, a step to its right
    static readonly string[] GaitSlotNames = { "walk", "run", "sprint", "strafe_left", "strafe_right" };
    static readonly Gait[] PuppetGaits = new Gait[GaitSlots];
    static readonly double[] PuppetPace = new double[GaitSlots];   // the pace it was learned at, for a person's legs (speed / sqrt(leg scale))
    static int _puppetGaitsVersion;
    static bool _puppetGaitsLoaded, _puppetGaitsDirty, _puppetGaitsNew;
    static double _puppetGaitsSavedAt = -1000, _puppetGaitsDirtyAt;
    static string PuppetGaitFile => Path.Combine(ModLog.DataDir, "puppet-gaits.json");
    static readonly JsonSerializerOptions GaitJson = new() { IncludeFields = true };

    sealed class GaitFileRec { public string Kind = ""; public double Period, Pace; public float SkelHip; public int Bones; public float[] U, Dy, Q; }
    sealed class GaitFileData { public int Version = 1; public List<GaitFileRec> Gaits = new(); }

    sealed partial class Body
    {
        public int GaitSeed = -1;                                   // the store's version its missing gaits were last filled from
        public readonly bool[] GaitOwn = new bool[GaitSlots];       // learned by this body itself (else the store's)
        public bool GaitSeedLogged;
    }

    static void LoadPuppetGaits()
    {
        if (_puppetGaitsLoaded) return;
        _puppetGaitsLoaded = true;
        try
        {
            if (!File.Exists(PuppetGaitFile)) return;
            var data = JsonSerializer.Deserialize<GaitFileData>(File.ReadAllText(PuppetGaitFile), GaitJson);
            int got = 0;
            foreach (var r in data?.Gaits ?? new())
            {
                int slot = Array.IndexOf(GaitSlotNames, r?.Kind ?? "");
                if (slot < 0 || r.U == null || r.Dy == null || r.Q == null) continue;
                int n = r.U.Length, bones = r.Bones;
                if (n < 8 || n > 400 || bones < 7 || bones > 32 || r.Dy.Length != n || r.Q.Length != n * bones * 4 || r.Period < 0.4 || r.Period > 3.0) continue;
                bool ok = true;
                for (int k = 0; k < n && ok; k++) ok = float.IsFinite(r.U[k]) && float.IsFinite(r.Dy[k]) && r.U[k] >= 0f && r.U[k] <= 1f && (k == 0 || r.U[k] >= r.U[k - 1]);
                for (int k = 0; k < r.Q.Length && ok; k++) ok = float.IsFinite(r.Q[k]);
                if (!ok) continue;
                var g = new Gait { U = (float[])r.U.Clone(), F = new AnimFrame[n], Period = r.Period, Speed = 0 };
                for (int k = 0; k < n; k++)
                {
                    var d = new Matrix[bones];
                    for (int i = 0; i < bones; i++)
                    {
                        int at = (k * bones + i) * 4;
                        var q = new Quaternion(r.Q[at], r.Q[at + 1], r.Q[at + 2], r.Q[at + 3]);
                        d[i] = q.LengthSquared() > 1e-6f ? Matrix.CreateFromQuaternion(Quaternion.Normalize(q)) : Matrix.Identity;
                    }
                    g.F[k] = new AnimFrame { D = d, RootDy = r.Dy[k], SkelHip = r.SkelHip, T = 0 };
                }
                PuppetGaits[slot] = g; PuppetPace[slot] = Math.Max(0, r.Pace); got++;
            }
            if (got > 0)
            {
                _puppetGaitsVersion++;
                ModLog.Write($"grid npcs: the puppet's steps kept from before: {string.Join(", ", Enumerable.Range(0, GaitSlots).Where(s => PuppetGaits[s] != null).Select(s => $"{GaitSlotNames[s].Replace('_', ' ')} ({PuppetGaits[s].Period:0.00} s a cycle)"))}: two-legged bodies stride with them from their first step");
            }
        }
        catch (Exception e) { ModLog.Error("grid npcs: reading the puppet's kept steps", e); }
    }

    /// <summary>A cycle a body just learned goes into the store (slot: 0..2 its walk, run, sprint; 3, 4 a step to its
    /// left, right), for every body, and is saved.</summary>
    static void KeepPuppetGait(Body b, int slot, Gait g)
    {
        if (slot < 0 || slot >= GaitSlots || g == null) return;
        b.GaitOwn[slot] = true;
        bool first = PuppetGaits[slot] == null;
        PuppetGaits[slot] = g;
        PuppetPace[slot] = slot < 3 ? g.Speed / Math.Sqrt(LegScale(b.Parts, b.Design.Height)) : 0;
        if (first) { _puppetGaitsVersion++; _puppetGaitsNew = true; }
        if (!_puppetGaitsDirty) { _puppetGaitsDirty = true; _puppetGaitsDirtyAt = ServerClock.Elapsed.TotalSeconds; }
    }

    /// <summary>A body's missing cycles filled from the store (its own, once learned, take their place).</summary>
    static void SeedGaits(Body b)
    {
        LoadPuppetGaits();
        b.GaitSeed = _puppetGaitsVersion;
        if (b.Legs != null) return;   // (two or more legs on a side: its own gait, GridNpcLegs.cs)
        double scale = Math.Sqrt(LegScale(b.Parts, b.Design.Height));
        int filled = 0;
        for (int s = 0; s < GaitSlots; s++)
        {
            var g = PuppetGaits[s];
            if (g == null || b.GaitOwn[s]) continue;
            var mine = new Gait { U = g.U, F = g.F, Period = g.Period, Speed = s < 3 ? PuppetPace[s] * scale : 0 };
            if (s < 3) { if (!ReferenceEquals(b.Gaits[s]?.F, g.F)) { b.Gaits[s] = mine; filled++; } }
            else if (!ReferenceEquals(b.Strafes[s - 3]?.F, g.F)) { b.Strafes[s - 3] = mine; filled++; }
        }
        if (filled > 0 && !b.GaitSeedLogged)
        {
            b.GaitSeedLogged = true;
            ModLog.Write($"grid npcs: a '{b.Design.Name}' strides with its puppet's kept steps ({filled} cycle(s)) until it has learned its own");
        }
    }

    /// <summary>Each tick: the store saved once something new is in it (a first cycle soon, later ones now and then).</summary>
    static void SavePuppetGaitsIfDue(double now)
    {
        if (!_puppetGaitsDirty) return;
        if (now - _puppetGaitsDirtyAt < 2.0) return;
        if (!_puppetGaitsNew && now - _puppetGaitsSavedAt < 120.0) return;
        SavePuppetGaits();
        _puppetGaitsSavedAt = now;
    }

    internal static void SavePuppetGaits()
    {
        if (!_puppetGaitsDirty) return;
        _puppetGaitsDirty = false; _puppetGaitsNew = false;
        try
        {
            var data = new GaitFileData();
            for (int s = 0; s < GaitSlots; s++)
            {
                var g = PuppetGaits[s];
                if (g == null || g.F.Length == 0) continue;
                int n = g.F.Length, bones = g.F.Min(f => f.D.Length);
                var r = new GaitFileRec { Kind = GaitSlotNames[s], Period = g.Period, Pace = PuppetPace[s], SkelHip = g.F[0].SkelHip, Bones = bones, U = (float[])g.U.Clone(), Dy = new float[n], Q = new float[n * bones * 4] };
                for (int k = 0; k < n; k++)
                {
                    r.Dy[k] = g.F[k].RootDy;
                    for (int i = 0; i < bones; i++)
                    {
                        var q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(g.F[k].D[i]));
                        int at = (k * bones + i) * 4;
                        r.Q[at] = q.X; r.Q[at + 1] = q.Y; r.Q[at + 2] = q.Z; r.Q[at + 3] = q.W;
                    }
                }
                data.Gaits.Add(r);
            }
            Directory.CreateDirectory(ModLog.DataDir);
            File.WriteAllText(PuppetGaitFile, JsonSerializer.Serialize(data, GaitJson));
            if (!_puppetGaitsSaveLogged) { _puppetGaitsSaveLogged = true; ModLog.Write($"grid npcs: the puppet's steps are kept ({data.Gaits.Count} cycle(s): {string.Join(", ", data.Gaits.Select(x => x.Kind.Replace('_', ' ')))}): every two-legged body strides with them from its first step, in the next world too"); }
        }
        catch (Exception e) { ModLog.Error("grid npcs: keeping the puppet's steps", e); }
    }
    static bool _puppetGaitsSaveLogged;
}
