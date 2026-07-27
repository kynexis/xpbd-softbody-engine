using System;

namespace SpaceSurvival.Core;

public struct GridTile
{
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

    public bool IsStructure => TileTypeId >= 1 && TileTypeId <= 9 || TileTypeId >= 12 && TileTypeId <= 15;
    public bool IsHazard => TileTypeId >= 20 && TileTypeId <= 29;

    public static GridTile Empty => new GridTile();

    // --- Structure Tile Factories ---
    public static GridTile CreateHull(float health = 1f) => new GridTile { TileTypeId = 1, Health = health, Flags = 1 };
    public static GridTile CreateCorridor(float health = 1f) => new GridTile { TileTypeId = 2, Health = health, Flags = 2 };
    public static GridTile CreateGenerator(float health = 1f, byte powerSupply = 10) => new GridTile { TileTypeId = 3, Health = health, PowerSupply = powerSupply, Flags = (byte)(1 | 4) };
    public static GridTile CreateVent(float health = 1f) => new GridTile { TileTypeId = 4, Health = health, Flags = (byte)(2 | 8) };
    public static GridTile CreateThrusterMain(float health = 1f) => new GridTile { TileTypeId = 5, Health = health, Flags = (byte)(1 | 16) };
    public static GridTile CreateThrusterReverse(float health = 1f) => new GridTile { TileTypeId = 6, Health = health, Flags = (byte)(1 | 16) };
    public static GridTile CreateThrusterStrafe(float health = 1f) => new GridTile { TileTypeId = 7, Health = health, Flags = (byte)(1 | 16) };
    public static GridTile CreateRCS(float health = 1f) => new GridTile { TileTypeId = 8, Health = health, Flags = (byte)(1 | 16) };
    public static GridTile CreatePilotSeat(float health = 1f) => new GridTile { TileTypeId = 9, Health = health, Flags = (byte)(2 | 32) };

    public static GridTile CreateStorage(float health = 1f) => new GridTile { TileTypeId = 12, Health = health, Flags = 1 };
    public static GridTile CreateBattery(float health = 1f) => new GridTile { TileTypeId = 13, Health = health, Flags = (byte)(1 | 4) }; // IsSolid | IsPowered
    public static GridTile CreateLifeSupport(float health = 1f) => new GridTile { TileTypeId = 14, Health = health, Flags = (byte)(1 | 4) }; // IsSolid | IsPowered
    public static GridTile CreateAirlock(float health = 1f) => new GridTile { TileTypeId = 15, Health = health, Flags = 1 };

    // --- Natural Tile Factories ---
    public static GridTile CreateRock(float health = 3f) => new GridTile { TileTypeId = 10, Health = health, Flags = (byte)(1 | 64) };
    public static GridTile CreateOre(float health = 5f) => new GridTile { TileTypeId = 11, Health = health, Flags = (byte)(1 | 64) };

    // --- Biological Hazard Factories ---
    public static GridTile CreateBiomass(float health = 2f) => new GridTile { TileTypeId = 20, Health = health, Flags = (byte)(1 | 128) };
}