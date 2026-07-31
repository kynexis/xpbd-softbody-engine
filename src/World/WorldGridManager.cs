using System.Collections.Generic;
using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.Creatures;
using SpaceSurvival.Creatures.Physics;

namespace SpaceSurvival.World;

[GlobalClass]
public partial class WorldGridManager : Node2D
{
    [Export] public int GridWidth { get; set; } = 128;
    [Export] public int GridHeight { get; set; } = 128;
    [Export] public float TileSize { get; set; } = 16f;

    public WorldGridData Grid { get; private set; } = null!;
    public WorldSDFData SDF { get; private set; } = null!;
    public CreaturePhysicsManager PhysicsManager { get; private set; } = null!;

    private TileMapLayer _tileMap = null!;
    private readonly Dictionary<ushort, Vector2I> _tileAtlasMap = new();

    private bool _showSDFDebug = false;

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;

        Grid = new WorldGridData(GridWidth, GridHeight);
        SDF = new WorldSDFData(GridWidth, GridHeight);

        CreateTileMapLayer();
        SetupPlaceholderAtlas();

        // 1. Generate procedural cave map
        GenerateProceduralCavern();

        // 2. Compute Signed Distance Field for wall collision forces
        SDF.RecalculateFull(Grid);

        // 3. Attach CreaturePhysicsManager directly to WorldGridManager (World Space)
        PhysicsManager = new CreaturePhysicsManager { Name = "CreaturePhysicsManager" };
        PhysicsManager.Initialize(Grid, SDF, TileSize);
        AddChild(PhysicsManager);
    }

    private void CreateTileMapLayer()
    {
        _tileMap = new TileMapLayer { Name = "WorldTileMap" };
        AddChild(_tileMap);

        var texture = CreatePlaceholderTexture();
        var tileSet = new TileSet 
        { 
            TileSize = new Vector2I((int)TileSize, (int)TileSize) 
        };

        var source = new TileSetAtlasSource
        {
            Texture = texture,
            TextureRegionSize = new Vector2I((int)TileSize, (int)TileSize)
        };

        for (int i = 0; i < 8; i++)
        {
            source.CreateTile(new Vector2I(i, 0));
        }

        tileSet.AddSource(source, 0);
        _tileMap.TileSet = tileSet;
    }

    private ImageTexture CreatePlaceholderTexture()
    {
        int size = (int)TileSize;
        int cols = 8;
        var image = Image.CreateEmpty(cols * size, size, false, Image.Format.Rgba8);

        var colors = new Color[]
        {
            new Color(0f, 0f, 0f, 0f),           // 0: Transparent Air / Open Space
            new Color(0.25f, 0.28f, 0.35f),     // 1: Cave Wall (Grey Rock)
            new Color(0.15f, 0.65f, 0.40f),     // 2: Nutrient Rock (Teal/Green)
            new Color(0.85f, 0.20f, 0.15f),     // 3: Acid Pool (Red)
            new Color(0.20f, 0.50f, 0.90f)      // 4: Fluid Vent (Blue)
        };

        for (int i = 0; i < cols; i++)
        {
            Color col = (i < colors.Length) ? colors[i] : Colors.Magenta;
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                image.SetPixel(i * size + x, y, col);
        }

        return ImageTexture.CreateFromImage(image);
    }

    private void SetupPlaceholderAtlas()
    {
        for (ushort i = 0; i < 8; i++)
            _tileAtlasMap[i] = new Vector2I(i, 0);
    }

    /// <summary>
    /// Generates large, widely-spaced islands with open water/channels.
    /// </summary>
    public void GenerateProceduralCavern(int seed = 1337)
    {
        var noise = new FastNoiseLite();
        noise.Seed = seed;
        noise.NoiseType = FastNoiseLite.NoiseTypeEnum.Simplex;
    
        // --- KEY CHANGE 1: Lower frequency = much larger islands & wider channels ---
        noise.Frequency = 0.015f; 

        int borderThickness = 3;

        for (int y = 0; y < GridHeight; y++)
        {
            for (int x = 0; x < GridWidth; x++)
            {
                // Enforce outer world border
                if (x < borderThickness || x >= GridWidth - borderThickness ||
                    y < borderThickness || y >= GridHeight - borderThickness)
                {
                    Grid.SetTile(x, y, GridTile.CreateCaveWall());
                    continue;
                }

                float sample = noise.GetNoise2D(x, y);

                // --- KEY CHANGE 2: Higher thresholds = ~80% open water space ---
                if (sample > 0.35f)
                {
                    Grid.SetTile(x, y, GridTile.CreateCaveWall());
                }
                else if (sample < -0.40f)
                {
                    Grid.SetTile(x, y, GridTile.CreateNutrientRock());
                }
                else
                {
                    Grid.SetTile(x, y, GridTile.Empty);
                }
            }
        }

        SyncVisuals();
    }

    public void SyncVisuals()
    {
        var dirtyCells = Grid.FlushDirtyCells();

        foreach (var cell in dirtyCells)
        {
            var tile = Grid.GetTile(cell.X, cell.Y);

            if (tile.IsEmpty)
            {
                _tileMap.SetCell(cell, -1);
                continue;
            }

            Vector2I atlasPos = _tileAtlasMap.TryGetValue(tile.TileTypeId, out var mapped)
                ? mapped
                : new Vector2I(1, 0);

            _tileMap.SetCell(cell, 0, atlasPos, alternativeTile: tile.Rotation);
        }
    }

    public void SpawnCreature(Vector2 worldPosition)
    {
        PhysicsManager.SpawnCreature(this, worldPosition);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventKey keyEvent && keyEvent.Pressed && !keyEvent.IsEcho())
        {
            if (keyEvent.Keycode == Key.F1)
            {
                _showSDFDebug = !_showSDFDebug;
                QueueRedraw();
            }
            else if (keyEvent.Keycode == Key.C)
            {
                Vector2 mouseWorld = GetGlobalMousePosition();
                SpawnCreature(mouseWorld);
            }
        }
    }

    public override void _Process(double delta)
    {
        SyncVisuals();
    }

    public override void _Draw()
    {
        if (_showSDFDebug)
        {
            Vector2 halfTile = new Vector2(TileSize * 0.5f, TileSize * 0.5f);

            for (int y = 0; y < GridHeight; y++)
            {
                for (int x = 0; x < GridWidth; x++)
                {
                    Vector2 cellCenter = new Vector2(x * TileSize, y * TileSize) + halfTile;
                    float dist = SDF.GetDistance(x, y);

                    if (dist > 0f)
                    {
                        Vector2 grad = SDF.GetGradient(x, y);
                        if (grad.LengthSquared() > 0f)
                        {
                            Vector2 arrowEnd = cellCenter + grad * (TileSize * 0.4f);
                            DrawLine(cellCenter, arrowEnd, Colors.Lime, 1.5f);
                        }

                        Color dotColor = Colors.Cyan.Lerp(Colors.DarkBlue, System.Math.Min(dist / 8f, 1f));
                        DrawCircle(cellCenter, System.Math.Max(1.5f, 4f - dist * 0.4f), dotColor);
                    }
                }
            }
        }
    }
}