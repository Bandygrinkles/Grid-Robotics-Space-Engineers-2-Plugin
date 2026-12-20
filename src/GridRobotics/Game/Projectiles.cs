using System;
using GridRobotics.Sheets;

namespace GridRobotics.Game;

/// <summary>The projectiles sheet (design/sheets/projectiles.json, built into Sheets.g.cs): the orbitals' beacons.</summary>
static class Projectiles
{
    /// <summary>An orbital's beacon (null: none in the sheet; tools/sheets.py makes sure each orbital has one).</summary>
    public static ProjectilesRow BeaconOf(string orbital) =>
        Array.Find(Data.Projectiles, r => r.Type == "beacon" && r.Orbital == orbital);
}
