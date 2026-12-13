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

    private ColorRect _sdfVisualRect = null!;
    private ShaderMaterial _sdfMaterial = null!;
    private ImageTexture _sdfTexture = null!;

    private bool _showSDFDebug = false;

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;

        Grid = new WorldGridData(GridWidth, GridHeight);
        SDF = new WorldSDFData(GridWidth, GridHeight);

        GenerateProceduralCavern();
        SDF.RecalculateFull(Grid);

        SetupSDFShaderVisuals();

        PhysicsManager = new CreaturePhysicsManager { Name = "CreaturePhysicsManager" };
        PhysicsManager.Initialize(Grid, SDF, TileSize);
        AddChild(PhysicsManager);
    }

    private void SetupSDFShaderVisuals()
    {
        var shader = GD.Load<Shader>("res://assets/shaders/cave_wall.gdshader");
        if (shader == null)
        {
            GD.PrintErr("Failed to load shader at res://assets/shaders/cave_wall.gdshader");
            return;
        }

        _sdfMaterial = new ShaderMaterial { Shader = shader };
        _sdfTexture = SDF.CreateSDFTexture();
        _sdfMaterial.SetShaderParameter("sdf_texture", _sdfTexture);

        _sdfVisualRect = new ColorRect
        {
            Name = "SDFWallRenderer",
            Position = Vector2.Zero,
            Size = new Vector2(GridWidth * TileSize, GridHeight * TileSize),
            Material = _sdfMaterial,
            ZIndex = -2
        };

        AddChild(_sdfVisualRect);
    }

    public void RefreshSDF()
    {
        SDF.RecalculateFull(Grid);
        if (_sdfTexture != null)
        {
            _sdfTexture.Update(SDF.CreateSDFImage());
        }
        else
        {
            _sdfTexture = SDF.CreateSDFTexture();
            _sdfMaterial?.SetShaderParameter("sdf_texture", _sdfTexture);
        }
    }

    /// <summary>
    /// Generates smooth, continuous island shapes with wide navigable open water.
    /// </summary>
    public void GenerateProceduralCavern(int seed = 1337)
    {
        var noise = new FastNoiseLite
        {
            Seed = seed,
            NoiseType = FastNoiseLite.NoiseTypeEnum.Simplex,
            Frequency = 0.012f // Lower frequency = larger islands and wider open water
        };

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

                // Clean single threshold: sample > 0.18 is solid wall, otherwise open water
                if (sample > 0.18f)
                {
                    Grid.SetTile(x, y, GridTile.CreateCaveWall());
                }
                else
                {
                    Grid.SetTile(x, y, GridTile.Empty);
                }
            }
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