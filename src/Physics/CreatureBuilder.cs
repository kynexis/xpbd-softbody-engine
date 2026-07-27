using System.Collections.Generic;
using Godot;

namespace SpaceSurvival.Physics;

public static class CreatureBuilder
{
    public static Dictionary<Vector2I, CellData> CreateDefaultBlueprint()
    {
        var blueprint = new Dictionary<Vector2I, CellData>();
        Vector2I center = Vector2I.Zero;

        blueprint[center] = new CellData(center, CellType.Heart);

        Vector2I[] directions = new Vector2I[]
        {
            new Vector2I(1, 0),  new Vector2I(1, -1),  new Vector2I(0, -1),
            new Vector2I(-1, 0), new Vector2I(-1, 1),  new Vector2I(0, 1)
        };

        foreach (var dir in directions)
        {
            blueprint[dir] = new CellData(dir, CellType.Basic);
        }

        return blueprint;
    }

    public static void BuildCreatureFromData(Creature creature, Dictionary<Vector2I, CellData> data)
    {
        if (data == null || data.Count == 0) return;

        var physicsCells = new Dictionary<Vector2I, PhysicsCell>();
        var connectionCounts = new Dictionary<int, int>();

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

        // --- Part 1B: Center the Blueprint Positions ---
        Vector2 blueprintCenter = Vector2.Zero;
        foreach (var cell in creature.Cells)
        {
            blueprintCenter += cell.LocalBlueprintPosition;
        }
        blueprintCenter /= creature.Cells.Count;

        foreach (var cell in creature.Cells)
        {
            cell.Position = cell.LocalBlueprintPosition - blueprintCenter;
            cell.OldPosition = cell.Position;
        }

        // --- Part 2: Build Primary 1st-Neighbor Springs (Hex Distance 1) ---
        var processedPairs = new HashSet<long>();

        foreach (CellData cellDataA in data.Values)
        {
            Vector2I posA = cellDataA.HexPosition;
            PhysicsCell cellA = physicsCells[posA];
            CellTypeProperties propsA = CellProperties.Properties[cellA.Type];

            Vector2I[] neighbors = new Vector2I[]
            {
                posA + new Vector2I(1, 0),  posA + new Vector2I(-1, 0),
                posA + new Vector2I(0, 1),  posA + new Vector2I(0, -1),
                posA + new Vector2I(1, -1), posA + new Vector2I(-1, 1)
            };

            foreach (Vector2I posB in neighbors)
            {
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

        // --- Part 3: Build 2nd-Neighbor Cross-Bracing Springs (Replaces Trigonometric Angular Springs) ---
        // Connecting cells across 2 hex hops provides full shear/bending resistance using 100% distance math!
        foreach (CellData cellA_Data in data.Values)
        {
            PhysicsCell cellA = physicsCells[cellA_Data.HexPosition];

            foreach (CellData cellB_Data in data.Values)
            {
                PhysicsCell cellB = physicsCells[cellB_Data.HexPosition];
                if (cellA.ID >= cellB.ID) continue;

                Vector2I diff = cellA_Data.HexPosition - cellB_Data.HexPosition;
                int hexDist = (Mathf.Abs(diff.X) + Mathf.Abs(diff.Y) + Mathf.Abs(diff.X + diff.Y)) / 2;

                // Hex distance 2 = 2nd-degree neighbor across a central pivot cell
                if (hexDist == 2)
                {
                    long pairKey = GetPairKey(cellA.ID, cellB.ID);
                    if (processedPairs.Contains(pairKey)) continue;

                    float unbendA = cellA.Properties.Unbend;
                    float unbendB = cellB.Properties.Unbend;
                    float averageUnbend = (unbendA + unbendB) / 2.0f;
                    float effectiveStiffness = averageUnbend * creature.GlobalUnbendMultiplier * 2.0f;

                    float restingLength = cellA.LocalBlueprintPosition.DistanceTo(cellB.LocalBlueprintPosition);

                    // Add as a distance spring! Zero Atan2/Rotated overhead.
                    creature.AddSpring(cellA, cellB, restingLength, effectiveStiffness);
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