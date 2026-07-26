using System;

namespace SpaceSurvival.Core;

public struct ShipTile
{
    /// <summary>
    /// Tile Type IDs:
    /// 0 = Empty
    /// 1 = Hull Armor
    /// 2 = Corridor
    /// 3 = Generator
    /// 4 = Vent
    /// 5 = Thruster Main
    /// 6 = Thruster Reverse
    /// 7 = Thruster Strafe
    /// 8 = RCS Steering
    /// 9 = Pilot Seat / Cockpit
    /// 10 = Asteroid Rock
    /// 11 = Asteroid Ore
    /// </summary>
    public ushort TileTypeId;

    public float Health;
    public byte PowerSupply;
    public byte Flags; // bit0=IsHull, bit1=IsWalkable, bit2=IsPowered, bit3=IsVent, bit4=IsThruster, bit5=IsPilotSeat, bit6=IsAsteroid

    public bool IsEmpty => TileTypeId == 0;
    public bool IsIntact => Health > 0.01f;
    public bool IsHull => (Flags & 1) != 0;
    public bool IsWalkable => (Flags & 2) != 0;
    public bool IsPowered => (Flags & 4) != 0;
    public bool IsVent => (Flags & 8) != 0;
    public bool IsThruster => (Flags & 16) != 0;
    public bool IsPilotSeat => (Flags & 32) != 0;
    public bool IsAsteroid => (Flags & 64) != 0;

    public static ShipTile Empty => new ShipTile();

    public static ShipTile CreateHull(float health = 1f) => new ShipTile
    {
        TileTypeId = 1,
        Health = health,
        Flags = 1 // IsHull
    };

    public static ShipTile CreateCorridor(float health = 1f) => new ShipTile
    {
        TileTypeId = 2,
        Health = health,
        Flags = 2 // IsWalkable
    };

    public static ShipTile CreateGenerator(float health = 1f, byte powerSupply = 10) => new ShipTile
    {
        TileTypeId = 3,
        Health = health,
        PowerSupply = powerSupply,
        Flags = 4 // IsPowered
    };

    public static ShipTile CreateVent(float health = 1f) => new ShipTile
    {
        TileTypeId = 4,
        Health = health,
        Flags = (byte)(2 | 8) // IsWalkable | IsVent
    };

    public static ShipTile CreateThrusterMain(float health = 1f) => new ShipTile
    {
        TileTypeId = 5,
        Health = health,
        Flags = 16 // IsThruster
    };

    public static ShipTile CreateThrusterReverse(float health = 1f) => new ShipTile
    {
        TileTypeId = 6,
        Health = health,
        Flags = 16 // IsThruster
    };

    public static ShipTile CreateThrusterStrafe(float health = 1f) => new ShipTile
    {
        TileTypeId = 7,
        Health = health,
        Flags = 16 // IsThruster
    };

    public static ShipTile CreateRCS(float health = 1f) => new ShipTile
    {
        TileTypeId = 8,
        Health = health,
        Flags = 16 // IsThruster
    };

    public static ShipTile CreatePilotSeat(float health = 1f) => new ShipTile
    {
        TileTypeId = 9,
        Health = health,
        Flags = (byte)(2 | 32) // IsWalkable | IsPilotSeat
    };

    public static ShipTile CreateRock(float health = 3f) => new ShipTile
    {
        TileTypeId = 10,
        Health = health,
        Flags = (byte)(1 | 64) // IsHull | IsAsteroid
    };

    public static ShipTile CreateOre(float health = 5f) => new ShipTile
    {
        TileTypeId = 11,
        Health = health,
        Flags = (byte)(1 | 64) // IsHull | IsAsteroid
    };
}