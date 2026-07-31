using System;

namespace SpaceSurvival.Core;

public struct GridTile
{
    public ushort TileTypeId;
    public float Health;
    public byte Flags; // bit0=IsSolid, bit1=IsHazard, bit2=IsNutrient, bit3=IsVent
    public byte Rotation;

    public bool IsEmpty => TileTypeId == 0;
    public bool IsIntact => Health > 0.01f;
    
    public bool IsSolid => (Flags & 1) != 0;
    public bool IsHazard => (Flags & 2) != 0;
    public bool IsNutrient => (Flags & 4) != 0;
    public bool IsVent => (Flags & 8) != 0;

    public static GridTile Empty => new GridTile();

    // --- Environment Tile Factories ---
    // Solid organic cavern / asteroid rock wall
    public static GridTile CreateCaveWall(float health = 10f) 
        => new GridTile { TileTypeId = 1, Health = health, Flags = 1 };

    // Harvestable / edible biomass reef rock
    public static GridTile CreateNutrientRock(float health = 5f) 
        => new GridTile { TileTypeId = 2, Health = health, Flags = (byte)(1 | 4) };

    // Toxic/acid pool tile that damages physics cells
    public static GridTile CreateAcidPool(float health = 1f) 
        => new GridTile { TileTypeId = 3, Health = health, Flags = 2 };

    // Water/fluid vent that applies directional current forces
    public static GridTile CreateFluidVent(byte rotation = 0) 
        => new GridTile { TileTypeId = 4, Health = 1f, Flags = 8, Rotation = rotation };
}