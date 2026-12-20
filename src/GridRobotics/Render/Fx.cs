using System;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Render;

/// <summary>Light-weight effects drawn through the game's 3D UI layer (beacon beams, tracers, blasts, the orbital pad).</summary>
public static class Fx
{
    static UI3DSessionComponent U => World.UI3D;

    static Vector3 Rel(Vector3D p) => (Vector3)(p - World.CameraPos);

    public static ColorSRGB Hex(string hex, float alpha = 1f)
    {
        int v = int.Parse(hex, System.Globalization.NumberStyles.HexNumber);
        return new ColorSRGB((byte)((v >> 16) & 255), (byte)((v >> 8) & 255), (byte)(v & 255), (byte)(alpha * 255));
    }

    public static void Line(Vector3D a, Vector3D b, ColorSRGB c, float thickness, bool throughWalls = false)
    {
        if (U == null) return;
        U.DrawLine(Rel(a), c, Rel(b), c, thickness, throughWalls ? UI3DSessionComponent.DepthBehavior.Both : UI3DSessionComponent.DepthBehavior.InFront, constantThickness: false);
    }

    /// <summary>A world-space line whose thickness stays the same on screen.</summary>
    public static void ScreenLine(Vector3D a, Vector3D b, ColorSRGB c, float pixels, bool throughWalls = false)
    {
        if (U == null) return;
        U.DrawLine(Rel(a), c, Rel(b), c, pixels, throughWalls ? UI3DSessionComponent.DepthBehavior.Both : UI3DSessionComponent.DepthBehavior.InFront, constantThickness: true);
    }

    public static void Quad(Vector3D center, Vector3 axisX, Vector3 axisY, ColorSRGB c, bool throughWalls)
    {
        if (U == null) return;
        var o = Rel(center);
        U.DrawQuad(o - axisX - axisY, o + axisX - axisY, o + axisX + axisY, o - axisX + axisY, c,
            throughWalls ? UI3DSessionComponent.DepthBehavior.Both : UI3DSessionComponent.DepthBehavior.InFront);
    }

    /// <summary>A flat ring on the ground.</summary>
    public static void Ring(Vector3D center, Vector3 up, float radius, ColorSRGB c, float thickness, int segments = 32)
    {
        var a = Vector3.Normalize(Vector3.Cross(up, MathF.Abs(up.Y) < 0.9f ? Vector3.Up : Vector3.Right));
        var b = Vector3.Cross(up, a);
        Vector3D prev = center + (Vector3D)(a * radius);
        for (int i = 1; i <= segments; i++)
        {
            float t = i * MathF.PI * 2 / segments;
            Vector3D p = center + (Vector3D)((a * MathF.Cos(t) + b * MathF.Sin(t)) * radius);
            Line(prev, p, c, thickness);
            prev = p;
        }
    }

    /// <summary>A rough glowing ball made of crossed quads facing the camera.</summary>
    public static void Glow(Vector3D center, float radius, ColorSRGB c)
    {
        Quad(center, World.CameraRight * radius, World.CameraUp * radius, c, false);
    }

    public static void Text(Vector3D at, string text, ColorSRGB c, float scale)
    {
        if (U == null) return;
        try { U.AddText(in at, text, c, null, scale, Keen.VRage.Core.Render.IMeshConsumer.TextAlignmentEnum.AlignLeft, ignoreBounds: true, depth: false); }
        catch { }
    }
}
