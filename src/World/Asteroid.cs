using System;
using System.Collections.Generic;
using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.Player;

namespace SpaceSurvival.World;

public partial class Asteroid : RigidBody2D
{
    [Export] public int GridWidth { get; set; } = 20;
    [Export] public int GridHeight { get; set; } = 20;
    [Export] public float TileSize { get; set; } = 16f;

    public ShipGridData Grid { get; private set; } = null!;
    public ShipSDFData SDF { get; private set; } = null!;

    private TileMapLayer _tileMap = null!;

    public override void _Ready()
    {
        GravityScale = 0f;
        LinearDamp = 0.05f;
        AngularDamp = 0.1f;
        Mass = 50f;

        Grid = new ShipGridData(GridWidth, GridHeight);
        SDF = new ShipSDFData(GridWidth, GridHeight);

        SetupTileMap();
    }

    private void SetupTileMap()
    {
        _tileMap = new TileMapLayer { Name = "AsteroidTileMap" };

        var tileSet = new TileSet { TileSize = new Vector2I((int)TileSize, (int)TileSize) };
        var source = new TileSetAtlasSource
        {
            Texture = CreatePlaceholderTexture(),
            TextureRegionSize = new Vector2I((int)TileSize, (int)TileSize)
        };

        for (int i = 0; i < 12; i++)
            source.CreateTile(new Vector2I(i, 0));

        tileSet.AddSource(source, 0);
        _tileMap.TileSet = tileSet;
        AddChild(_tileMap);
    }

    private ImageTexture CreatePlaceholderTexture()
    {
        int tileSize = (int)TileSize;
        int cols = 12;
        var image = Image.CreateEmpty(cols * tileSize, tileSize, false, Image.Format.Rgba8);

        var colors = new Color[]
        {
            new Color(0f, 0f, 0f, 0f),         // 0: Empty
            new Color(0.4f, 0.45f, 0.55f),      // 1: hull
            new Color(0.3f, 0.35f, 0.4f),       // 2: corridor
            new Color(0.6f, 0.5f, 0.2f),        // 3: generator
            new Color(0.2f, 0.5f, 0.3f),        // 4: vent
            new Color(0.9f, 0.3f, 0.1f),        // 5: Thruster Main
            new Color(0.8f, 0.2f, 0.5f),        // 6: Thruster Reverse
            new Color(0.2f, 0.6f, 0.9f),        // 7: Thruster Strafe
            new Color(0.9f, 0.8f, 0.2f),        // 8: RCS
            new Color(0.1f, 0.8f, 0.8f),        // 9: Pilot Seat
            new Color(0.45f, 0.38f, 0.3f),      // 10: Asteroid Rock
            new Color(0.95f, 0.75f, 0.1f)       // 11: Asteroid Ore
        };

        for (int i = 0; i < cols; i++)
        {
            for (int y = 0; y < tileSize; y++)
                for (int x = 0; x < tileSize; x++)
                    image.SetPixel(i * tileSize + x, y, colors[i]);
        }

        return ImageTexture.CreateFromImage(image);
    }

    public void GenerateProcedural(int seed)
    {
        var noise = new FastNoiseLite();
        noise.Seed = seed;
        noise.NoiseType = FastNoiseLite.NoiseTypeEnum.Simplex;
        noise.Frequency = 0.08f;

        Vector2 center = new Vector2(GridWidth * 0.5f, GridHeight * 0.5f);
        float baseRadius = Math.Min(GridWidth, GridHeight) * 0.42f;

        for (int y = 0; y < GridHeight; y++)
        {
            for (int x = 0; x < GridWidth; x++)
            {
                Vector2 pos = new Vector2(x, y);
                float dist = pos.DistanceTo(center);
                float noiseVal = noise.GetNoise2D(x * 12f, y * 12f);
                float radiusOffset = noiseVal * (baseRadius * 0.35f);

                if (dist <= (baseRadius + radiusOffset))
                {
                    if (dist < baseRadius * 0.35f)
                        Grid.SetTile(x, y, GridTile.CreateOre());
                    else
                        Grid.SetTile(x, y, GridTile.CreateRock());
                }
            }
        }

        SDF.RecalculateFull(Grid);
        SyncVisuals();
    }

    public bool DamageTileAtWorldPos(Vector2 worldPos, float damageAmount, out Vector2 hitTileWorldPos)
    {
        hitTileWorldPos = Vector2.Zero;
        Vector2 localPos = ToLocal(worldPos);

        int gx = Mathf.FloorToInt(localPos.X / TileSize);
        int gy = Mathf.FloorToInt(localPos.Y / TileSize);

        if (!Grid.IsInBounds(gx, gy)) return false;

        ref var tile = ref Grid.GetTileRef(gx, gy);
        if (tile.IsEmpty) return false;

        hitTileWorldPos = ToGlobal(new Vector2((gx + 0.5f) * TileSize, (gy + 0.5f) * TileSize));
        tile.Health -= damageAmount;

        if (tile.Health <= 0f)
        {
            // Spawn ItemDrop in World Space when tile disintegrates!
            ItemType dropType = tile.TileTypeId == 11 ? ItemType.GoldOre : ItemType.RockChunk;
            SpawnItemDrop(hitTileWorldPos, dropType);

            Grid.SetTile(gx, gy, GridTile.Empty);
            SDF.RecalculateRegion(Grid, gx, gy, 6);
        }
        else
        {
            Grid.MarkDirty(gx, gy);
        }

        SyncVisuals();
        return true;
    }
    
    private void SpawnItemDrop(Vector2 worldPos, ItemType itemType)
    {
        var drop = new ItemDrop
        {
            Item = itemType,
            Quantity = 1,
            GlobalPosition = worldPos
        };

        GetParent()?.AddChild(drop); // Spawn directly into World Space
    }

    private void SyncVisuals()
    {
        var dirtyCells = Grid.FlushDirtyCells();

        foreach (var cell in dirtyCells)
        {
            var tile = Grid.GetTile(cell.X, cell.Y);

            if (tile.IsEmpty)
            {
                _tileMap.SetCell(cell, -1);
            }
            else
            {
                _tileMap.SetCell(cell, 0, new Vector2I(tile.TileTypeId, 0));
            }
        }
    }
}