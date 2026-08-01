using System.Collections.Generic;
using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.Creatures.Physics;

namespace SpaceSurvival.Creatures;

public static class CreatureBuilder
{
    public static Dictionary<Vector2I, CellData> CreateLargeBlueprint(int hexRadius = 5)
    {
        var blueprint = new Dictionary<Vector2I, CellData>();

        for (int q = -hexRadius; q <= hexRadius; q++)
        {
            int r1 = Mathf.Max(-hexRadius, -q - hexRadius);
            int r2 = Mathf.Min(hexRadius, -q + hexRadius);

            for (int r = r1; r <= r2; r++)
            {
                Vector2I hex = new Vector2I(q, r);
                int distance = (Mathf.Abs(q) + Mathf.Abs(r) + Mathf.Abs(q + r)) / 2;

                CellType type = (distance < hexRadius) ? CellType.Heart : CellType.Basic;
                blueprint[hex] = new CellData(hex, type);
            }
        }

        return blueprint;
    }

    public static Dictionary<Vector2I, CellData> CreateDefaultBlueprint()
    {
        return CreateLargeBlueprint(5);
    }

    public static void CalculateCellSteeringWeights(Creature creature)
    {
        if (creature.Cells.Count == 0) return;

        // Blueprint forward direction is Up (0, -1) in Godot 2D canvas space
        Vector2 blueprintForward = Vector2.Up;

        float minDot = float.MaxValue;
        float maxDot = float.MinValue;

        foreach (var cell in creature.Cells)
        {
            float dot = cell.LocalBlueprintPosition.Dot(blueprintForward);
            if (dot < minDot) minDot = dot;
            if (dot > maxDot) maxDot = dot;
        }

        float range = maxDot - minDot;

        // Guard against 1-cell or flat horizontal creatures
        if (range < 0.001f)
        {
            foreach (var cell in creature.Cells)
            {
                cell.SteeringWeight = 1.0f;
            }
            return;
        }

        // Assign gradient: 0.15 (tail) -> 1.0 (head)
        foreach (var cell in creature.Cells)
        {
            float dot = cell.LocalBlueprintPosition.Dot(blueprintForward);
            float normalizedPos = (dot - minDot) / range; // 0.0 at tail, 1.0 at head
            cell.SteeringWeight = Mathf.Lerp(0.10f, 2.0f, normalizedPos);
        }
    }

    public static void BuildCreatureFromData(Creature creature, Dictionary<Vector2I, CellData> data)
    {
        if (data == null || data.Count == 0) return;
        
        // Save original blueprint on creature for long-term regrowth
        creature.OriginalBlueprint = new Dictionary<Vector2I, CellData>(data);

        var physicsCells = new Dictionary<Vector2I, PhysicsCell>();
        var connectionCounts = new Dictionary<int, int>();

        Vector2I[] hexNeighborDirections = new Vector2I[]
        {
            new Vector2I(1, 0),  new Vector2I(-1, 0),
            new Vector2I(0, 1),  new Vector2I(0, -1),
            new Vector2I(1, -1), new Vector2I(-1, 1)
        };

        // --- Part 1: Instantiate Physics Cells ---
        foreach (CellData cellData in data.Values)
        {
            CellTypeProperties props = CellProperties.Properties[cellData.Type];
            Vector2 perfectBlueprintPos = HexGrid.HexToWorld(cellData.HexPosition);

            var newCell = new PhysicsCell(Vector2.Zero, perfectBlueprintPos, cellData.HexPosition, cellData.Type, props);
            
            newCell.Mass *= creature.GlobalMassMultiplier;
            newCell.Radius *= creature.GlobalRadiusMultiplier;

            creature.AddCell(newCell);
            physicsCells[cellData.HexPosition] = newCell;
            connectionCounts[newCell.ID] = 0;
        }

        // --- Part 1B: Detect 2-Ring Surface Shell (Outer Surface + Sub-Surface Bumper) ---
        var ring1Hexes = new HashSet<Vector2I>();

        // Step 1: Detect Ring 1 (Outermost boundary)
        foreach (CellData cellData in data.Values)
        {
            int neighborCount = 0;
            foreach (var dir in hexNeighborDirections)
            {
                if (physicsCells.ContainsKey(cellData.HexPosition + dir))
                {
                    neighborCount++;
                }
            }

            if (neighborCount < 6)
            {
                ring1Hexes.Add(cellData.HexPosition);
            }
        }

        // Step 2: Mark Ring 1 AND Ring 2 (sub-surface) cells as IsSurfaceCell = true
        foreach (CellData cellData in data.Values)
        {
            PhysicsCell cell = physicsCells[cellData.HexPosition];

            if (ring1Hexes.Contains(cellData.HexPosition))
            {
                cell.IsSurfaceCell = true;
                continue;
            }

            // Check if adjacent to Ring 1 (Ring 2 sub-surface shell)
            bool isRing2 = false;
            foreach (var dir in hexNeighborDirections)
            {
                if (ring1Hexes.Contains(cellData.HexPosition + dir))
                {
                    isRing2 = true;
                    break;
                }
            }

            cell.IsSurfaceCell = isRing2;
        }

        // --- Part 1C: Center Blueprint Positions ---
        Vector2 blueprintCenter = Vector2.Zero;
        foreach (var cell in creature.Cells)
        {
            blueprintCenter += cell.LocalBlueprintPosition;
        }
        blueprintCenter /= creature.Cells.Count;

        foreach (var cell in creature.Cells)
        {
            cell.Position = cell.LocalBlueprintPosition - blueprintCenter;
            cell.PreviousPosition = cell.Position;
        }

        // Calculate Head-to-Tail steering gradient weights
        CalculateCellSteeringWeights(creature);

        // --- Part 2: Build Primary 1st-Neighbor Springs ---
        var processedPairs = new HashSet<long>();

        foreach (CellData cellDataA in data.Values)
        {
            Vector2I posA = cellDataA.HexPosition;
            PhysicsCell cellA = physicsCells[posA];
            CellTypeProperties propsA = CellProperties.Properties[cellA.Type];

            foreach (Vector2I dir in hexNeighborDirections)
            {
                Vector2I posB = posA + dir;
                if (physicsCells.TryGetValue(posB, out PhysicsCell cellB))
                {
                    long pairKey = GetPairKey(cellA.ID, cellB.ID);
                    if (processedPairs.Contains(pairKey)) continue;

                    CellTypeProperties propsB = CellProperties.Properties[cellB.Type];

                    if (connectionCounts[cellA.ID] < propsA.Max_connections &&
                        connectionCounts[cellB.ID] < propsB.Max_connections)
                    {
                        creature.AddSpring(cellA, cellB, creature);
                        connectionCounts[cellA.ID]++;
                        connectionCounts[cellB.ID]++;
                        processedPairs.Add(pairKey);
                    }
                }
            }
        }

        // --- Part 3: Build 2nd-Neighbor Cross-Bracing Springs ---
        foreach (var cellB_Data in data.Values)
        {
            PhysicsCell cellB = physicsCells[cellB_Data.HexPosition];
            
            List<PhysicsCell> validNeighbors = new List<PhysicsCell>();
            foreach (var dir in hexNeighborDirections)
            {
                if (physicsCells.TryGetValue(cellB_Data.HexPosition + dir, out var nCell))
                {
                    validNeighbors.Add(nCell);
                }
            }

            for (int i = 0; i < validNeighbors.Count; i++)
            {
                for (int j = i + 1; j < validNeighbors.Count; j++)
                {
                    PhysicsCell cellA = validNeighbors[i];
                    PhysicsCell cellC = validNeighbors[j];

                    if (creature.AreCellsConnected(cellA.ID, cellC.ID)) continue;

                    long pairKey = GetPairKey(cellA.ID, cellC.ID);
                    if (processedPairs.Contains(pairKey)) continue;

                    float unbendA = cellA.Properties.Unbend;
                    float unbendC = cellC.Properties.Unbend;
                    float averageUnbend = (unbendA + unbendC) / 2.0f;
                    float effectiveStiffness = averageUnbend * creature.GlobalUnbendMultiplier * 1f;

                    float restingLength = cellA.LocalBlueprintPosition.DistanceTo(cellC.LocalBlueprintPosition);

                    creature.AddSpring(cellA, cellC, restingLength, effectiveStiffness);
                    processedPairs.Add(pairKey);
                }
            }
        }

        // --- Part 4: Build 3rd-Neighbor Vertebral Spine Springs ---
        foreach (var cellA in creature.Cells)
        {
            Vector2I posA = cellA.HexPosition;

            foreach (Vector2I dir in hexNeighborDirections)
            {
                Vector2I posD = posA + (dir * 3);

                if (physicsCells.TryGetValue(posD, out PhysicsCell cellD))
                {
                    if (creature.AreCellsConnected(cellA.ID, cellD.ID)) continue;

                    long pairKey = GetPairKey(cellA.ID, cellD.ID);
                    if (processedPairs.Contains(pairKey)) continue;

                    float unbendA = cellA.Properties.Unbend;
                    float unbendD = cellD.Properties.Unbend;
                    float averageUnbend = (unbendA + unbendD) / 2.0f;
                    
                    float effectiveStiffness = averageUnbend * creature.GlobalUnbendMultiplier * 0.70f;
                    float restingLength = cellA.LocalBlueprintPosition.DistanceTo(cellD.LocalBlueprintPosition);

                    creature.AddSpring(cellA, cellD, restingLength, effectiveStiffness);
                    processedPairs.Add(pairKey);
                }
            }
        }
    }

    private static long GetPairKey(int idA, int idB)
    {
        int id1 = (idA < idB) ? idA : idB;
        int id2 = (idA < idB) ? idB : idA;
        return (long)id1 << 32 | (long)id2;
    }
}