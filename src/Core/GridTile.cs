using System;

namespace SpaceSurvival.Core;

public struct GridTile
{
    /// <summary>
    /// Tile Type Categories:
    /// 0       = Empty
    /// 1  - 9  = Structure Tiles (Hull, Corridor, Generator, Thrusters, Cockpit)
    /// 10 - 19 = Natural Tiles (Rock, Ore, Ice)
    /// 20 - 29 = Biological Hazard Tiles (Alien Biomass, Conductive Slime)
    /// </summary>
    public ushort TileTypeId;

    public float Health;
    public byte PowerSupply;
    public byte Flags; // bit0=IsSolid, bit1=IsWalkable, bit2=IsPowered, bit3=IsVent, bit4=IsThruster, bit5=IsPilotSeat, bit6=IsNatural, bit7=IsBiological

    public bool IsEmpty => TileTypeId == 0;
    public bool IsIntact => Health > 0.01f;
    
    public bool IsSolid => (Flags & 1) != 0;
    public bool IsWalkable => (Flags & 2) != 0;
    public bool IsPowered => (Flags & 4) != 0;
    public bool IsVent => (Flags & 8) != 0;
    public bool IsThruster => (Flags & 16) != 0;
    public bool IsPilotSeat => (Flags & 32) != 0;
    public bool IsNatural => (Flags & 64) != 0;
    public bool IsBiological => (Flags & 128) != 0;

    // Helper Category Checks
    public bool IsStructure => TileTypeId >= 1 && TileTypeId <= 9;
    public bool IsHazard => TileTypeId >= 20 && TileTypeId <= 29;

    public static GridTile Empty => new GridTile();

    // --- Structure Tile Factories ---
    public static GridTile CreateHull(float health = 1f) => new GridTile
    {
        TileTypeId = 1,
        Health = health,
        Flags = 1 // IsSolid
    };

    public static GridTile CreateCorridor(float health = 1f) => new GridTile
    {
        TileTypeId = 2,
        Health = health,
        Flags = 2 // IsWalkable
    };

    public static GridTile CreateGenerator(float health = 1f, byte powerSupply = 10) => new GridTile
    {
        TileTypeId = 3,
        Health = health,
        PowerSupply = powerSupply,
        Flags = 4 // IsPowered
    };

    public static GridTile CreateVent(float health = 1f) => new GridTile
    {
        TileTypeId = 4,
        Health = health,
        Flags = (byte)(2 | 8) // IsWalkable | IsVent
    };

    public static GridTile CreateThrusterMain(float health = 1f) => new GridTile
    {
        TileTypeId = 5,
        Health = health,
        Flags = 16 // IsThruster
    };

    public static GridTile CreateThrusterReverse(float health = 1f) => new GridTile
    {
        TileTypeId = 6,
        Health = health,
        Flags = 16 // IsThruster
    };

    public static GridTile CreateThrusterStrafe(float health = 1f) => new GridTile
    {
        TileTypeId = 7,
        Health = health,
        Flags = 16 // IsThruster
    };

    public static GridTile CreateRCS(float health = 1f) => new GridTile
    {
        TileTypeId = 8,
        Health = health,
        Flags = 16 // IsThruster
    };

    public static GridTile CreatePilotSeat(float health = 1f) => new GridTile
    {
        TileTypeId = 9,
        Health = health,
        Flags = (byte)(2 | 32) // IsWalkable | IsPilotSeat
    };

    // --- Natural Tile Factories ---
    public static GridTile CreateRock(float health = 3f) => new GridTile
    {
        TileTypeId = 10,
        Health = health,
        Flags = (byte)(1 | 64) // IsSolid | IsNatural
    };

    public static GridTile CreateOre(float health = 5f) => new GridTile
    {
        TileTypeId = 11,
        Health = health,
        Flags = (byte)(1 | 64) // IsSolid | IsNatural
    };

    // --- Biological Hazard Factories (Prepared for Phase 5!) ---
    public static GridTile CreateBiomass(float health = 2f) => new GridTile
    {
        TileTypeId = 20,
        Health = health,
        Flags = (byte)(1 | 128) // IsSolid | IsBiological
    };
}