using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.Editor;
using SpaceSurvival.Physics;
using SpaceSurvival.Player;
using SpaceSurvival.Ship;

namespace SpaceSurvival.Grid;

[GlobalClass]
public partial class ShipGridManager : Node2D
{
    [Export] public int GridWidth { get; set; } = 32;
    [Export] public int GridHeight { get; set; } = 32;
    [Export] public float TileSize { get; set; } = 16f;

    public ShipGridData Grid { get; private set; } = null!;
    public ShipSDFData SDF { get; private set; } = null!;

    private RigidBody2D _rigidBody = null!;
    private TileMapLayer _tileMap = null!;
    private Camera2D _flightCamera = null!;
    private PlayerController _player = null!;

    private readonly Dictionary<ushort, Vector2I> _tileAtlasMap = new();
    private readonly Dictionary<Vector2I, Inventory> _storageInventories = new();
    private readonly List<Creature> _creatures = new();
    private readonly SpatialGrid _spatialGrid = new SpatialGrid(8);

    private bool _showSDFDebug = false;

    private ShipBlueprintEditor _editor = null!;
    private bool _isBuildMode = false;
    
    // Power Grid State
    public float StoredPower { get; set; } = 120f;
    public float MaxPowerCapacity { get; private set; } = 200f;
    public bool IsLifeSupportActive { get; private set; } = true;
    
    // Performance Profiling
    private System.Diagnostics.Stopwatch _profStopwatch = new System.Diagnostics.Stopwatch();
    private float _profTimer = 0f;
    private double _timeGridClear = 0;
    private double _timeSprings = 0;
    private double _timeCollisions = 0;
    private double _timeSDF = 0;
    private double _timePhysicsIntegration = 0;
    private double _timeSystems = 0;
    private double _timeOrientations = 0;

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;

        Grid = new ShipGridData(GridWidth, GridHeight);
        SDF = new ShipSDFData(GridWidth, GridHeight);

        CreateRigidBody();
        CreateTileMapLayer();
        SetupPlaceholderAtlas();
        BuildInitialLayout();

        SDF.RecalculateFull(Grid);

        SetupPlayer();
        SetupEditor();
        SetupShipController();
    }

    private void SetupPlayer()
    {
        _player = new PlayerController { Name = "PlayerController" };
        _rigidBody.AddChild(_player);

        var laser = new MiningLaser { Name = "MiningLaser" };
        _player.AddChild(laser);
    }

    private void SetupShipController()
    {
        var controller = new ShipController { Name = "ShipController" };
        AddChild(controller);
    }

    private void SetupEditor()
    {
        _editor = new ShipBlueprintEditor
        {
            GridWidth = GridWidth,
            GridHeight = GridHeight,
            TileSize = TileSize,
            Visible = false,
            ProcessMode = ProcessModeEnum.Disabled,
            TargetCamera = _flightCamera
        };

        _rigidBody.AddChild(_editor);
    }

    private void CreateRigidBody()
    {
        _rigidBody = new RigidBody2D
        {
            Name = "ShipRigidBody",
            GravityScale = 0f,
            LinearDamp = 0.2f,
            AngularDamp = 1.0f,
            Mass = 10f,
            Inertia = 2000f
        };
        AddChild(_rigidBody);

        _flightCamera = new Camera2D
        {
            Name = "FlightCamera",
            Enabled = true,
            Position = new Vector2(GridWidth * TileSize * 0.5f, GridHeight * TileSize * 0.5f),
            Zoom = new Vector2(1.2f, 1.2f)
        };
        _rigidBody.AddChild(_flightCamera);
    }

    private void CreateTileMapLayer()
    {
        _tileMap = new TileMapLayer { Name = "ShipTileMap" };
        _tileMap.Material = null;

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

        for (int i = 0; i < 16; i++)
        {
            Vector2I atlasCoords = new Vector2I(i, 0);
            source.CreateTile(atlasCoords);

            int alt1 = source.CreateAlternativeTile(atlasCoords);
            var data1 = source.GetTileData(atlasCoords, alt1);
            data1.Transpose = true; data1.FlipV = true;

            int alt2 = source.CreateAlternativeTile(atlasCoords);
            var data2 = source.GetTileData(atlasCoords, alt2);
            data2.FlipH = true; data2.FlipV = true;

            int alt3 = source.CreateAlternativeTile(atlasCoords);
            var data3 = source.GetTileData(atlasCoords, alt3);
            data3.Transpose = true; data3.FlipH = true;
        }

        tileSet.AddSource(source, 0);
        _tileMap.TileSet = tileSet;
        _rigidBody.AddChild(_tileMap);
    }

    private ImageTexture CreatePlaceholderTexture()
    {
        int tileSize = (int)TileSize;
        int cols = 16;

        var image = Image.CreateEmpty(cols * tileSize, tileSize, false, Image.Format.Rgba8);

        var colors = new Color[]
        {
            new Color(0.1f, 0.1f, 0.15f, 0f), // 0: transparent
            new Color(0.4f, 0.45f, 0.55f), // 1: hull
            new Color(0.3f, 0.35f, 0.4f), // 2: corridor
            new Color(0.6f, 0.5f, 0.2f), // 3: generator
            new Color(0.2f, 0.5f, 0.3f), // 4: vent
            new Color(0.9f, 0.3f, 0.1f), // 5: Main Thruster
            new Color(0.8f, 0.2f, 0.5f), // 6: Reverse Thruster
            new Color(0.2f, 0.6f, 0.9f), // 7: Strafe Thruster
            new Color(0.9f, 0.8f, 0.2f), // 8: RCS Thruster
            new Color(0.1f, 0.8f, 0.8f), // 9: Pilot Seat
            new Color(0.45f, 0.38f, 0.3f), // 10: Rock
            new Color(0.95f, 0.75f, 0.1f), // 11: Ore
            new Color(0.1f, 0.7f, 0.3f), // 12: Storage Container (Teal)
            new Color(0.2f, 0.8f, 0.2f), // 13: Battery
            new Color(0.2f, 0.4f, 0.8f), // 14: Life Support
            new Color(0.9f, 0.1f, 0.8f), // 15: Airlock / Exit Door (Magenta)
        };

        for (int i = 0; i < cols; i++)
        {
            for (int y = 0; y < tileSize; y++)
            for (int x = 0; x < tileSize; x++)
                image.SetPixel(i * tileSize + x, y, colors[i]);
        }

        return ImageTexture.CreateFromImage(image);
    }

    private void SetupPlaceholderAtlas()
    {
        for (ushort i = 0; i < 16; i++)
            _tileAtlasMap[i] = new Vector2I(i, 0);
    }

    private void BuildInitialLayout()
    {
        int halfW = GridWidth / 2; // 16
        int halfH = GridHeight / 2; // 16
        int hullThickness = 2;

        for (int y = 0; y < GridHeight; y++)
        {
            for (int x = 0; x < GridWidth; x++)
            {
                bool isHullZone = x < hullThickness || x >= GridWidth - hullThickness
                                                    || y < hullThickness || y >= GridHeight - hullThickness;

                if (isHullZone)
                    Grid.SetTile(x, y, GridTile.CreateHull());
                else
                    Grid.SetTile(x, y, GridTile.CreateCorridor());
            }
        }

        // Symmetrical Hardware Layout
        Grid.SetTile(halfW - 1, halfH, GridTile.CreatePilotSeat());
        Grid.SetTile(halfW, halfH, GridTile.CreatePilotSeat());

        Grid.SetTile(halfW - 2, halfH, GridTile.CreateGenerator());
        Grid.SetTile(halfW + 1, halfH, GridTile.CreateGenerator());

        Grid.SetTile(halfW - 2, halfH + 1, GridTile.CreateBattery());
        Grid.SetTile(halfW + 1, halfH + 1, GridTile.CreateLifeSupport());

        Grid.SetTile(halfW - 1, halfH + 1, GridTile.CreateStorage());
        Grid.SetTile(halfW, halfH + 1, GridTile.CreateStorage());

        Grid.SetTile(halfW - 1, 0, GridTile.CreateAirlock());
        Grid.SetTile(halfW, 0, GridTile.CreateAirlock());
        Grid.SetTile(halfW - 1, GridHeight - 1, GridTile.CreateAirlock());
        Grid.SetTile(halfW, GridHeight - 1, GridTile.CreateAirlock());

        Grid.SetTile(halfW - 3, GridHeight - 1, GridTile.CreateThruster(rotation: 0));
        Grid.SetTile(halfW - 2, GridHeight - 1, GridTile.CreateThruster(rotation: 0));
        Grid.SetTile(halfW + 1, GridHeight - 1, GridTile.CreateThruster(rotation: 0));
        Grid.SetTile(halfW + 2, GridHeight - 1, GridTile.CreateThruster(rotation: 0));

        Grid.SetTile(halfW - 2, 0, GridTile.CreateThruster(rotation: 2));
        Grid.SetTile(halfW + 1, 0, GridTile.CreateThruster(rotation: 2));

        Grid.SetTile(0, halfH, GridTile.CreateThruster(rotation: 3));
        Grid.SetTile(0, halfH + 1, GridTile.CreateThruster(rotation: 3));
        Grid.SetTile(GridWidth - 1, halfH, GridTile.CreateThruster(rotation: 1));
        Grid.SetTile(GridWidth - 1, halfH + 1, GridTile.CreateThruster(rotation: 1));

        Grid.SetTile(0, 0, GridTile.CreateThruster(rotation: 2));
        Grid.SetTile(GridWidth - 1, 0, GridTile.CreateThruster(rotation: 2));
        Grid.SetTile(0, GridHeight - 1, GridTile.CreateThruster(rotation: 0));
        Grid.SetTile(GridWidth - 1, GridHeight - 1, GridTile.CreateThruster(rotation: 0));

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

    public void SpawnCreature(Vector2 localPosition)
    {
        var creature = new Creature
        {
            Name = $"Creature_{_creatures.Count}",
            CollisionGrid = _spatialGrid,
            Team = Team.Enemy
        };

        _rigidBody.AddChild(creature);
        _creatures.Add(creature);

        var blueprint = CreatureBuilder.CreateLargeBlueprint(5);
        CreatureBuilder.BuildCreatureFromData(creature, blueprint);

        Vector2 com = creature.GetCenterOfMass();
        Vector2 offset = localPosition - com;
        foreach (var cell in creature.Cells)
        {
            cell.Position += offset;
            cell.PreviousPosition += offset;
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_isBuildMode || _creatures.Count == 0) return;

        _profTimer += (float)delta;
        bool shouldReport = _profTimer >= 1.0f;

        // --- STEP 1: Spatial Grid & High-Level Game Logic (ONCE per frame) ---
        _profStopwatch.Restart();
        _spatialGrid.Clear();

        Vector2 playerPos = _player != null ? _player.Position : new Vector2(GridWidth * TileSize * 0.5f, GridHeight * TileSize * 0.5f);

        for (int c = 0; c < _creatures.Count; c++)
        {
            var creature = _creatures[c];
            if (creature.Cells.Count == 0) continue;

            // 1a. Register ONLY surface cells into Spatial Grid
            var creatureCells = creature.Cells;
            for (int i = 0; i < creatureCells.Count; i++)
            {
                if (creatureCells[i].IsSurfaceCell)
                {
                    _spatialGrid.RegisterCell(creatureCells[i]);
                }
            }

            // 1b. Update Cell Orientations & Steering Target ONCE per frame
            creature.UpdateCellOrientations();
            creature.UpdateAISteering(playerPos);
        }

        _timeGridClear = _profStopwatch.Elapsed.TotalMilliseconds;

        // --- STEP 2: Pure Substep Physical Simulation Loop ---
        int substeps = 4;
        float subDelta = (float)delta / substeps;

        _timeSprings = 0;
        _timeCollisions = 0;
        _timeSDF = 0;
        _timePhysicsIntegration = 0;

        for (int s = 0; s < substeps; s++)
        {
            // 2a. Apply Steering & Velocity Prediction
            _profStopwatch.Restart();
            for (int c = 0; c < _creatures.Count; c++)
            {
                var creature = _creatures[c];
                creature.ApplySteeringForces();

                for (int i = 0; i < creature.Cells.Count; i++)
                {
                    creature.Cells[i].IntegrateVelocity(subDelta);
                }
            }
            _timePhysicsIntegration += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2b. XPBD Internal Springs (Parallelized across CPU threads)
            _profStopwatch.Restart();
            Parallel.For(0, _creatures.Count, c =>
            {
                var creature = _creatures[c];
                creature.forceManager.ApplyRadialSpringForces(creature, subDelta);
            });
            _timeSprings += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2c. Inter-Creature Collisions (Subsampled to Substep 0 ONLY - 120Hz)
            _profStopwatch.Restart();
            if (s == 0)
            {
                for (int c = 0; c < _creatures.Count; c++)
                {
                    _creatures[c].forceManager.ApplyCollisionForces(_creatures[c]);
                }
            }
            _timeCollisions += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2d. SDF Environmental Wall Forces
            _profStopwatch.Restart();
            for (int c = 0; c < _creatures.Count; c++)
            {
                _creatures[c].forceManager.ApplyEnvironmentalForces(_creatures[c], SDF, Grid, TileSize);
            }
            _timeSDF += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2e. Velocity Derivation
            for (int c = 0; c < _creatures.Count; c++)
            {
                var creature = _creatures[c];
                for (int i = 0; i < creature.Cells.Count; i++)
                {
                    creature.Cells[i].UpdateVelocityFromPosition(subDelta);
                }
            }
        }

        // --- STEP 3: System Updates & GPU MultiMesh Buffer Update ---
        _profStopwatch.Restart();
        for (int c = 0; c < _creatures.Count; c++)
        {
            var creature = _creatures[c];
            creature.systemsManager.UpdateFrameSystems(creature, ambientTemperature: 20.0f, false, (float)delta);
            creature.UpdateRenderInstances(); 
        }

        _timeOrientations = _profStopwatch.Elapsed.TotalMilliseconds;

        if (shouldReport)
        {
            _profTimer = 0f;
            GD.Print($"=== OPTIMIZED XPBD PROFILER ({_creatures.Count} Creatures | {_creatures.Count * 91} Cells) ===");
            GD.Print($"1. Setup & Steering    : {_timeGridClear:F2} ms");
            GD.Print($"2. XPBD Radial Springs : {_timeSprings:F2} ms");
            GD.Print($"3. Inter-Collisions    : {_timeCollisions:F2} ms");
            GD.Print($"4. SDF Wall Forces     : {_timeSDF:F2} ms");
            GD.Print($"5. Velocity Prediction : {_timePhysicsIntegration:F2} ms");
            GD.Print($"6. Frame Systems/Draw  : {_timeOrientations:F2} ms");
            GD.Print($"TOTAL SUBSTEP SIM TIME : {(_timeSprings + _timeCollisions + _timeSDF + _timePhysicsIntegration):F2} ms");
            GD.Print("=================================================");
        }

        QueueRedraw();
    }

    public void ToggleBuildMode()
    {
        _isBuildMode = !_isBuildMode;

        if (_isBuildMode)
        {
            Engine.TimeScale = 0f;
            _editor.LoadFromShipManager(this);
            _editor.SetEditorVisible(true);
            _tileMap.Visible = false;
        }
        else
        {
            _editor.ApplyToShipManager(this);
            _editor.SetEditorVisible(false);
            _tileMap.Visible = true;

            _flightCamera.Position = new Vector2(GridWidth * TileSize * 0.5f, GridHeight * TileSize * 0.5f);
            Engine.TimeScale = 1f;
        }
    }
    
    public Inventory GetStorageInventory(Vector2I coords)
    {
        if (!_storageInventories.TryGetValue(coords, out var inventory))
        {
            inventory = new Inventory(16);
            _storageInventories[coords] = inventory;
        }
        return inventory;
    }
    
    private void UpdatePowerGridSimulation(float delta)
    {
        int generatorCount = 0;
        int batteryCount = 0;
        int lifeSupportCount = 0;

        for (int y = 0; y < GridHeight; y++)
        {
            for (int x = 0; x < GridWidth; x++)
            {
                var tile = Grid.GetTile(x, y);
                if (tile.IsEmpty || !tile.IsIntact) continue;

                if (tile.TileTypeId == 3) generatorCount++;
                if (tile.TileTypeId == 13) batteryCount++;
                if (tile.TileTypeId == 14) lifeSupportCount++;
            }
        }

        MaxPowerCapacity = 20f + (batteryCount * 100f);

        float powerGen = generatorCount * 15f;
        float powerDraw = lifeSupportCount * 6f;

        if (_player != null && _player.IsPiloting && (Input.IsKeyPressed(Key.W) || Input.IsKeyPressed(Key.S) || Input.IsKeyPressed(Key.A) || Input.IsKeyPressed(Key.D)))
        {
            powerDraw += 12f;
        }

        float netPowerChange = powerGen - powerDraw;
        StoredPower = Mathf.Clamp(StoredPower + netPowerChange * delta, 0f, MaxPowerCapacity);

        IsLifeSupportActive = StoredPower > 0f && lifeSupportCount > 0;
    }

    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventKey keyEvent && keyEvent.Pressed && !keyEvent.IsEcho())
        {
            if (keyEvent.Keycode == Key.B)
            {
                if (_player != null && _player.IsEVA)
                {
                    return;
                }

                ToggleBuildMode();
                GetViewport().SetInputAsHandled();
                return;
            }
        }

        if (_isBuildMode && @event is InputEventMouseButton wheelEvent && wheelEvent.Pressed)
        {
            if (wheelEvent.ButtonIndex == MouseButton.WheelUp)
            {
                _flightCamera.Zoom *= 1.1f;
            }
            else if (wheelEvent.ButtonIndex == MouseButton.WheelDown)
            {
                _flightCamera.Zoom *= 0.9f;
            }

            _flightCamera.Zoom = _flightCamera.Zoom.Clamp(new Vector2(0.3f, 0.3f), new Vector2(5.0f, 5.0f));
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_isBuildMode) return;

        if (@event is InputEventKey keyEvent && keyEvent.Pressed)
        {
            if (keyEvent.Keycode == Key.F1)
            {
                _showSDFDebug = !_showSDFDebug;
                QueueRedraw();
                return;
            }

            if (keyEvent.Keycode == Key.C)
            {
                Vector2 localMouse = _tileMap.ToLocal(GetGlobalMousePosition());
                SpawnCreature(localMouse);
                return;
            }
        }
    }

    public override void _Process(double delta)
    {
        if (!_isBuildMode)
        {
            UpdatePowerGridSimulation((float)delta);
            SyncVisuals();
        }
    }

    public override void _Draw()
    {
        if (_isBuildMode) return;

        Color starColor = new Color(1f, 1f, 1f, 0.25f);
        int starGridSize = 250;
        Vector2 shipWorldPos = _rigidBody.GlobalPosition;

        int startX = Mathf.FloorToInt((shipWorldPos.X - 2000) / starGridSize) * starGridSize;
        int endX = Mathf.FloorToInt((shipWorldPos.X + 2000) / starGridSize) * starGridSize;
        int startY = Mathf.FloorToInt((shipWorldPos.Y - 2000) / starGridSize) * starGridSize;
        int endY = Mathf.FloorToInt((shipWorldPos.Y + 2000) / starGridSize) * starGridSize;

        for (int x = startX; x <= endX; x += starGridSize)
        {
            for (int y = startY; y <= endY; y += starGridSize)
            {
                Vector2 localStarPos = _rigidBody.ToLocal(new Vector2(x, y));
                DrawCircle(localStarPos, 2f, starColor);
            }
        }

        if (_showSDFDebug)
        {
            Vector2 halfTile = new Vector2(TileSize * 0.5f, TileSize * 0.5f);

            for (int y = 0; y < GridHeight; y++)
            {
                for (int x = 0; x < GridWidth; x++)
                {
                    Vector2 cellCenter = _rigidBody.ToLocal(_tileMap.ToGlobal(new Vector2(x * TileSize, y * TileSize) + halfTile));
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