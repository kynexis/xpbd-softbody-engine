using Godot;
using System.Collections.Generic;
using System.Linq;
using SpaceSurvival.Physics;

// An enum to clearly define the possible teams.
// Placing it outside the class makes it accessible to other files without qualification.
public enum Team
{
    Player,
    Enemy,
    Neutral,
    Bacteria
}

public partial class Creature : Node2D
{
    #region Physics & Tuning Properties

    [ExportGroup("Physics Properties")]
    [Export]
    public float Gravity { get; set; }

    [Export]
    public int PhysicsSubsteps { get; set; } =
        4; // Amount of substeps higher = more stability but more performance cost

    [Export]
    public int CollisionSolverIterations { get; set; } =
        1; // Amount of iterations higher = more stability but more performance cost

    [Export] public float TurnSensitivity { get; set; } = 1.0f;
    [Export] public float RepulsionStrength { get; set; } = 30.0f;
    [Export] public float WallRepulsionStrength { get; set; } = 2000.0f;
    [Export] public float WallDamping { get; set; } = 1500.0f;
    [Export] public float SpringDamping { get; set; } = 1000.0f;
    [Export] public float AngularSpringDamping { get; set; } = 700.0f;
    [Export] public float AngularDrag { get; set; } = 50f;

    #endregion

    #region Core State & Managers

    [ExportGroup("Global Property Multipliers")]
    [Export]
    public float GlobalMassMultiplier { get; set; } = 1.0f;

    [Export] public float GlobalRadiusMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalStiffnessMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalUnbendMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalSwimSpeedMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalTurnSpeedMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalDragMultiplier { get; set; } = 1.0f;

    [ExportGroup("Debug Toggles")]
    [Export]
    public bool DebugDrawCellOrientations { get; set; }

    [Export] public bool DebugDrawRadialSprings { get; set; }
    [Export] public bool DebugDrawAngularSprings { get; set; }

    // --- Lists and Managers ---
    private RandomNumberGenerator rng = new();
    private List<PhysicsCell> cells = new();
    private List<PhysicsSpring> springs = new();
    private List<AngularSpring> angularSprings = new();
    private HashSet<PhysicsCell> cellSet = new();
    public CreatureForceManager forceManager = new();
    public CreatureSystemsManager systemsManager = new();
    public SpatialGrid CollisionGrid { get; set; }
    public List<PhysicsCell> Cells => cells;
    public List<PhysicsSpring> Springs => springs;
    public List<AngularSpring> AngularSprings => angularSprings;
    public HashSet<PhysicsCell> CellSet => cellSet;
    private HashSet<long> connectedCellPairs = new();

    // Lists for Emergent Damage/Health System
    private List<PhysicsCell> debrisCells = new();
    public List<PhysicsSpring> RadialSpringsToBreak { get; } = new();
    public List<AngularSpring> AngularSpringsToBreak { get; } = new();

    // --- Public Accessors for Debris (for SpatialGrid) ---
    public List<PhysicsCell> DebrisCells => debrisCells;

    // --- Aggregate & Global Properties ---
    public float SubDelta { get; private set; }
    public float AverageSeekerTurnSpeed { get; set; } = 0.0f;
    public int SeekerCellCount { get; set; } = 0;
    public Team Team { get; set; } = Team.Neutral;

    #endregion

    // Tuning Data
    public CreatureTuningData GetTuningData()
    {
        return new CreatureTuningData
        {
            RepulsionStrength = RepulsionStrength,
            WallRepulsionStrength = WallRepulsionStrength,
            WallDamping = WallDamping,
            SpringDamping = SpringDamping,
            AngularSpringDamping = AngularSpringDamping,
            AngularDrag = AngularDrag,
            GlobalMassMultiplier = GlobalMassMultiplier,
            GlobalRadiusMultiplier = GlobalRadiusMultiplier,
            GlobalStiffnessMultiplier = GlobalStiffnessMultiplier,
            GlobalUnbendMultiplier = GlobalUnbendMultiplier,
            GlobalSwimSpeedMultiplier = GlobalSwimSpeedMultiplier,
            GlobalTurnSpeedMultiplier = GlobalTurnSpeedMultiplier,
            GlobalDragMultiplier = GlobalDragMultiplier
        };
    }

    public void ApplyTuningData(CreatureTuningData data)
    {
        RepulsionStrength = data.RepulsionStrength;
        WallRepulsionStrength = data.WallRepulsionStrength;
        WallDamping = data.WallDamping;
        SpringDamping = data.SpringDamping;
        AngularSpringDamping = data.AngularSpringDamping;
        AngularDrag = data.AngularDrag;
        GlobalMassMultiplier = data.GlobalMassMultiplier;
        GlobalRadiusMultiplier = data.GlobalRadiusMultiplier;
        GlobalStiffnessMultiplier = data.GlobalStiffnessMultiplier;
        GlobalUnbendMultiplier = data.GlobalUnbendMultiplier;
        GlobalSwimSpeedMultiplier = data.GlobalSwimSpeedMultiplier;
        GlobalTurnSpeedMultiplier = data.GlobalTurnSpeedMultiplier;
        GlobalDragMultiplier = data.GlobalDragMultiplier;
    }

    // --- READ-ONLY EMERGENT PROPERTIES ---
    public float CurrentAngle
    {
        get
        {
            if (cells.Count == 0) return 0f;

            // THE FIX: The creature's "true" orientation is the average of all its
            // individual cell orientations. This is based on the blueprint and is
            // highly resistant to physical deformation.
            Vector2 averageOrientation = Vector2.Zero;
            foreach (var cell in cells)
            {
                averageOrientation += cell.Orientation;
            }

            if (averageOrientation.LengthSquared() == 0) return 0f;
            return averageOrientation.Angle();
        }
    }

    public Vector2 ForwardDirection => Vector2.FromAngle(CurrentAngle);

    public void UpdatePhysics(float delta)
    {
        // 1. Store the delta for this substep.
        SubDelta = delta;

        // 2. Perform integration for the main body.
        foreach (var cell in cells)
        {
            cell.Update(delta);
        }

        // 3. Perform integration for detached debris cells
        foreach (var cell in debrisCells)
        {
            cell.Update(delta);
        }
    }

    public void ApplyPlayerInputForces(float thrustInput, float turnInput, Vector2 frameCenterOfMass)
    {
        if (cells.Count == 0) return;

        // --- Part 1: Calculate the TOTAL potential force of the entire creature ---
        float totalSwimForce = 0;
        float totalTurnForce = 0;
        foreach (var cell in cells)
        {
            // Apply temperature penalties to each cell's contribution.
            const float baselineTemperature = 20.0f;
            const float movementTempFactor = 0.02f;
            const float playerThermalPenaltyReduction = 0.25f;

            float tempPenalty = 0.0f;
            if (cell.Temperature < baselineTemperature && Team == Team.Player)
            {
                tempPenalty = (baselineTemperature - cell.Temperature) * movementTempFactor *
                              playerThermalPenaltyReduction;
            }

            float movementModifier = Mathf.Max(0.0f, 1.0f - tempPenalty);

            totalSwimForce += cell.Properties.SwimSpeed * GlobalSwimSpeedMultiplier * movementModifier;
            totalTurnForce += cell.Properties.TurnSpeed * GlobalTurnSpeedMultiplier * movementModifier;
        }

        // --- Part 2: Calculate the force to apply PER CELL ---
        // We distribute the total force evenly among all cells.
        float swimForcePerCell = (cells.Count > 0) ? totalSwimForce / cells.Count : 0;
        float turnForcePerCell = (cells.Count > 0) ? totalTurnForce / cells.Count : 0;

        // --- Part 3: Apply the distributed forces ---
        Vector2 creatureForward = ForwardDirection;

        foreach (var cell in cells)
        {
            // Apply the EVENLY DISTRIBUTED swim force.
            cell.ApplyForce(creatureForward * thrustInput * swimForcePerCell);

            // Apply the EVENLY DISTRIBUTED turn force.
            Vector2 relativePos = cell.Position - frameCenterOfMass;
            Vector2 tangentialDir_CW = new Vector2(relativePos.Y, -relativePos.X);
            cell.ApplyForce(-tangentialDir_CW * turnInput * turnForcePerCell * TurnSensitivity);
        }
    }

    public void AddCell(PhysicsCell cell)
    {
        cell.ParentCreature = this; // Set the back-reference here.
        cells.Add(cell);
        cellSet.Add(cell);
    }

    public void AddSpring(PhysicsCell cellA, PhysicsCell cellB, Creature creature, float restingLength = -1f)
    {
        // --- THE BLUEPRINT-DRIVEN GEOMETRY FIX ---
        // The correct approach is to define the resting length as the distance BETWEEN the
        // cells in the blueprint itself. This ensures that when the creature spawns, the
        // radial springs have a displacement of zero, resulting in a stable initial state.
        // Now, both radial and angular springs are working towards the same goal: maintaining
        // the shape defined in the blueprint.
        float length = (restingLength == -1f)
            ? cellA.LocalBlueprintPosition.DistanceTo(cellB.LocalBlueprintPosition)
            : restingLength;

        // --- Pre-calculate the base stiffness ---
        var propsA = CellProperties.Properties[cellA.Type];
        var propsB = CellProperties.Properties[cellB.Type];
        float baseStiffness = (propsA.Stiffness + propsB.Stiffness) / 2.0f;

        // --- APPLY MULTIPLIER ---
        float effectiveStiffness = baseStiffness * creature.GlobalStiffnessMultiplier;

        // Pass the pre-calculated stiffness to the constructor.
        var spring = new PhysicsSpring(cellA, cellB, length, effectiveStiffness);
        springs.Add(spring);

        // We now create a single, unique 64-bit integer (long) from the two 32-bit IDs.
        // This is extremely fast and allocates no memory.
        int id1 = (cellA.ID < cellB.ID) ? cellA.ID : cellB.ID;
        int id2 = (cellA.ID > cellB.ID) ? cellA.ID : cellB.ID;
        long pairKey = (long)id1 << 32 | (long)id2;
        connectedCellPairs.Add(pairKey);
    }

    public void AddSpring(PhysicsCell cellA, PhysicsCell cellB, float restingLength, float baseStiffness)
    {
        var spring = new PhysicsSpring(cellA, cellB, restingLength, baseStiffness);
        springs.Add(spring);

        int id1 = (cellA.ID < cellB.ID) ? cellA.ID : cellB.ID;
        int id2 = (cellA.ID > cellB.ID) ? cellA.ID : cellB.ID;
        long pairKey = (long)id1 << 32 | (long)id2;
        connectedCellPairs.Add(pairKey);
    }

    // A fast way to check if two cells are connected.
    public bool AreCellsConnected(int idA, int idB)
    {
        int id1 = (idA < idB) ? idA : idB;
        int id2 = (idA < idB) ? idB : idA;
        long pairKey = (long)id1 << 32 | (long)id2;
        return connectedCellPairs.Contains(pairKey);
    }

    public void AddAngularSpring(PhysicsCell a, PhysicsCell b, PhysicsCell c, float baseStiffness, float restingAngle)
    {
        var spring = new AngularSpring(a, b, c, baseStiffness, restingAngle);
        angularSprings.Add(spring);
    }

    public Vector2 GetCenterOfMass()
    {
        if (cells.Count == 0) return Vector2.Zero;
        Vector2 centerOfMass = Vector2.Zero;
        foreach (var cell in cells) centerOfMass += cell.Position;
        return centerOfMass / cells.Count;
    }

    public void UpdateCellOrientations()
    {
        // Create a temporary dictionary to hold the sum of rotation vectors for each cell.
        var orientationVectors = new Dictionary<int, Vector2>();
        foreach (var cell in cells)
        {
            orientationVectors[cell.ID] = Vector2.Zero;
        }

        // Iterate through all springs to find neighbor pairs.
        foreach (var spring in springs)
        {
            var cellA = spring.CellA;
            var cellB = spring.CellB;

            // --- Calculate vectors in both blueprint and world space ---
            Vector2 blueprintVec = cellB.LocalBlueprintPosition - cellA.LocalBlueprintPosition;
            Vector2 worldVec = cellB.Position - cellA.Position;

            if (blueprintVec.LengthSquared() > 0 && worldVec.LengthSquared() > 0)
            {
                // Find the rotation that transforms the blueprint vector to the world vector.
                // We do this by rotating the world vector BACKWARDS by the blueprint angle.
                // The resulting vector represents the pure rotation.
                Vector2 rotation = worldVec.Rotated(-blueprintVec.Angle());

                // Add this rotation influence to both cells.
                // Cell A sees B in one direction, Cell B sees A in the opposite.
                orientationVectors[cellA.ID] += rotation;
                orientationVectors[cellB.ID] += rotation;
            }
        }

        // Now, normalize the summed vectors for each cell to get the final average orientation.
        foreach (var cell in cells)
        {
            Vector2 summedVector = orientationVectors[cell.ID];
            if (summedVector.LengthSquared() > 0)
            {
                cell.Orientation = summedVector.Normalized();
            }
            else
            {
                // If a cell has no neighbors, default to the creature's forward direction.
                cell.Orientation = ForwardDirection;
            }
        }
    }

    // --- For the manager to use after a non-splitting fracture ---
    public void SetSprings(List<PhysicsSpring> newRadial, List<AngularSpring> newAngular)
    {
        springs = newRadial;
        angularSprings = newAngular;
    }

    /// <summary>
    /// Rebuilds the fast HashSet lookup for connected cell pairs.
    /// This is necessary after a fracture because the spring connections have changed.
    /// This method is called by the CreatureFractureManager.
    /// </summary>
    public void RebuildConnectedCellPairs()
    {
        // 1. Clear the old lookup data.
        connectedCellPairs.Clear();

        // 2. Iterate through the NEW, current list of springs to build the lookup.
        foreach (var spring in springs)
        {
            // Create a unique, order-independent 64-bit key from the two 32-bit cell IDs.
            int id1 = (spring.CellA.ID < spring.CellB.ID) ? spring.CellA.ID : spring.CellB.ID;
            int id2 = (spring.CellA.ID > spring.CellB.ID) ? spring.CellA.ID : spring.CellB.ID;
            long pairKey = (long)id1 << 32 | (long)id2;
            connectedCellPairs.Add(pairKey);
        }
    }

    // This method reconstructs the creature's blueprint from its current state.
    public Dictionary<Vector2I, CellData> GetBlueprint()
    {
        var blueprint = new Dictionary<Vector2I, CellData>();
        foreach (var cell in cells)
        {
            // We only need the core information: hex position and cell type.
            var cellData = new CellData(cell.HexPosition, cell.Type);
            blueprint[cell.HexPosition] = cellData;
        }

        return blueprint;
    }
    
    /// <summary>
    /// Spawns a simple 3x3 blob of connected cells for testing physics in local space.
    /// </summary>
    public void SpawnTestBlob(Vector2 localSpawnPos)
    {
        // Create CellProperties if CellProperties.Properties isn't initialized
        var defaultProps = new CellTypeProperties
        {
            Mass = 1.0f,
            Radius = 6.0f,
            Stiffness = 300.0f,
            Unbend = 50.0f,
            Friction = 0.3f,
            DragParallel = 0.5f,
            DragPerpendicular = 1.0f,
            SwimSpeed = 200.0f,
            TurnSpeed = 100.0f,
            HeatCapacity = 1.0f,
            HeatConductivity = 0.5f,
            MaxBiomassStorage = 1.0f,
            BiomassRegenRate = 0.1f,
            EnvironmentalCooling = 0.1f
        };

        int gridDim = 3;
        float spacing = 12.0f;
        PhysicsCell[,] grid = new PhysicsCell[gridDim, gridDim];

        // 1. Create cells
        for (int y = 0; y < gridDim; y++)
        {
            for (int x = 0; x < gridDim; x++)
            {
                Vector2 offset = new Vector2((x - 1) * spacing, (y - 1) * spacing);
                Vector2 pos = localSpawnPos + offset;

                var cell = new PhysicsCell(pos, offset, new Vector2I(x, y), CellType.Heart, defaultProps);
                AddCell(cell);
                grid[x, y] = cell;
            }
        }

        // 2. Connect radial springs (orthogonal + diagonal)
        for (int y = 0; y < gridDim; y++)
        {
            for (int x = 0; x < gridDim; x++)
            {
                if (x < gridDim - 1) AddSpring(grid[x, y], grid[x + 1, y], 1.0f, 300.0f);
                if (y < gridDim - 1) AddSpring(grid[x, y], grid[x, y + 1], 1.0f, 300.0f);
                if (x < gridDim - 1 && y < gridDim - 1) AddSpring(grid[x, y], grid[x + 1, y + 1], 1.0f, 300.0f);
                if (x > 0 && y < gridDim - 1) AddSpring(grid[x, y], grid[x - 1, y + 1], 1.0f, 300.0f);
            }
        }
    }

    public override void _Draw()
    {
        // Get the unique Resource ID (RID) for this CanvasItem (the Creature node).
        // We will send all our drawing commands to this specific canvas item.
        Rid canvasItemRid = GetCanvasItem();

        // --- Draw Cells ---
        foreach (var cell in cells)
        {
            // --- 1. & 2. HEALTH & POISON: Draw the main cell body ---
            Color baseColor = CellProperties.Properties[cell.Type].DrawColor;
            Color healthColor = Color.FromHsv(baseColor.H, baseColor.S * cell.Health, baseColor.V, baseColor.A);
            Color finalColor = healthColor;
            if (cell.Poison > 0.01f)
            {
                float pulse = (Mathf.Sin(Time.GetTicksMsec() * 0.005f) + 1.0f) / 2.0f;
                float poisonBlendFactor = Mathf.Lerp(0.3f, 0.7f, pulse) * Mathf.Clamp(cell.Poison, 0, 1);
                finalColor = healthColor.Lerp(Colors.LawnGreen, poisonBlendFactor);
            }

            DrawCircle(cell.Position, cell.Radius, finalColor);
            // --- Draw a simple highlight to give a sense of volume ---
            // This creates a smaller, brighter circle offset towards a "light source" (e.g., top-left).
            Vector2 lightDirection = new Vector2(-0.3f, -0.3f).Normalized();
            Vector2 highlightPos = cell.Position + lightDirection * cell.Radius * 0.4f;
            float highlightRadius = cell.Radius * 0.3f;
            Color highlightColor = new Color(1f, 1f, 1f, 0.4f); // A soft, transparent white
            DrawCircle(highlightPos, highlightRadius, highlightColor);

            // --- Draw Debris Cells ---
            // We can draw them differently, e.g., with a fading alpha over time.

            // --- 3. VOLTAGE: Draw the glow using the RenderingServer ---
            //if (cell.Voltage > 1.0f)
            //{
            //float intensity = Mathf.Clamp(cell.Voltage / 500.0f, 0.0f, 1.0f);
            //int moteCount = (int)(10 * intensity);
            //var glowColor = new Color(1.0f, 1.0f, 0.8f, 0.1f + (intensity * 0.2f));
            //
            //for (int i = 0; i < moteCount; i++)
            //{
            //Vector2 offset = Vector2.FromAngle(rng.Randf() * Mathf.Pi * 2) * (rng.Randf() * cell.Radius * 0.8f);
            //Vector2 motePos = cell.Position + offset;
            //float moteRadius = cell.Radius * rng.Randf() * 0.4f;
            //DrawCircle(motePos, moteRadius, glowColor);
            //}
            //}
        }

        // --- Draw Debris Cells ---
        foreach (var cell in debrisCells)
        {
            // For now, just draw them like normal cells.
            // A future enhancement would be to add a 'lifetime' property and fade them out.
            DrawCircle(cell.Position, cell.Radius, Colors.DarkGray);
        }

        // --- DEBUG INFO DRAWING ---

        // --- Radial Spring Debug Drawing ---
        if (DebugDrawRadialSprings)
        {
            foreach (var spring in springs)
            {
                Vector2 posA = spring.CellA.Position;
                Vector2 posB = spring.CellB.Position;

                float currentLength = posA.DistanceTo(posB);
                float displacement = currentLength - spring.RestingLength;

                Color debugColor;
                // Check if the spring is compressed (length is too small)
                if (displacement < -0.01f)
                {
                    debugColor = Colors.Red; // Compressed
                }
                // Check if the spring is stretched (length is too large)
                else if (displacement > 0.01f)
                {
                    debugColor = Colors.Blue; // Stretched
                }
                else
                {
                    debugColor = Colors.Green; // Happy
                }

                DrawLine(posA, posB, debugColor, 0.1f);
            }
        }

        // --- Angular Spring Debug Drawing ---
        if (DebugDrawAngularSprings)
        {
            foreach (var spring in angularSprings)
            {
                // Get current world positions
                Vector2 posA = spring.CellA.Position;
                Vector2 posB = spring.CellB.Position;
                Vector2 posC = spring.CellC.Position;

                // Calculate the current angle IN THE EXACT SAME WAY as the physics engine.
                Vector2 vBA = posA - posB;
                Vector2 vBC = posC - posB;
                float currentAngle = Mathf.Atan2(vBA.Cross(vBC), vBA.Dot(vBC));

                // Calculate displacement to determine the color
                float displacement = currentAngle - spring.RestingAngle;
                if (displacement > Mathf.Pi) displacement -= Mathf.Pi * 2;
                if (displacement < -Mathf.Pi) displacement += Mathf.Pi * 2;

                Color debugColor;
                // Check if the spring is compressed (angle is too small)
                if (displacement < -0.01f)
                {
                    debugColor = Colors.Red; // Compressed
                }
                // Check if the spring is stretched (angle is too large)
                else if (displacement > 0.01f)
                {
                    debugColor = Colors.Blue; // Stretched
                }
                else
                {
                    debugColor = Colors.Green; // Happy
                }

                // Draw the two "arms" of the spring
                DrawLine(posA, posB, debugColor, 0.1f);
                DrawLine(posB, posC, debugColor, 0.1f);
            }
        }

        // --- Cell Orientation Debug Drawing ---
        if (DebugDrawCellOrientations)
        {
            foreach (var cell in cells)
            {
                // Draw a line from the cell's center in the direction of its local orientation.
                Vector2 endPoint = cell.Position + cell.Orientation * (cell.Radius * 1.5f);
                DrawLine(cell.Position, endPoint, Colors.Magenta, 0.15f);
            }
        }

        // Draw Lightning Bolt
        if (systemsManager.LastLightningBolt.HasValue)
        {
            var (start, end) = systemsManager.LastLightningBolt.Value;
            DrawLine(start, end, Colors.Yellow, 2.0f);
        }

        if (cells.Count > 0)
        {
            Vector2 centerOfMass = GetCenterOfMass();
            DrawLine(centerOfMass, centerOfMass + ForwardDirection * 5.0f, Colors.Red, 0.25f);
        }
    }
}