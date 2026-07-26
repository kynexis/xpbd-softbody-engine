using System.Collections.Generic;
using Godot;

namespace SpaceSurvival.Physics;

public static class CreatureBuilder
{
    /// <summary>
    /// Generates a default 7-cell Hex Star blueprint (1 Heart center + 6 Basic outer cells).
    /// </summary>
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

    /// <summary>
    /// Constructs a fully-formed Creature from a blueprint dictionary.
    /// Automatically calculates center of mass, radial springs, and CCW angular springs.
    /// </summary>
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

        // --- Part 2: Build Radial Springs ---
        var processedPairs = new HashSet<string>();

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
                    string pairKey = (cellA.ID < cellB.ID) ? $"{cellA.ID}-{cellB.ID}" : $"{cellB.ID}-{cellA.ID}";
                    if (processedPairs.Contains(pairKey)) continue;

                    CellTypeProperties propsB = CellProperties.Properties[cellB.Type];

                    bool canConnect = connectionCounts[cellA.ID] < propsA.Max_connections &&
                                      connectionCounts[cellB.ID] < propsB.Max_connections;

                    if (canConnect)
                    {
                        creature.AddSpring(cellA, cellB, creature);
                        connectionCounts[cellA.ID]++;
                        connectionCounts[cellB.ID]++;
                        processedPairs.Add(pairKey);
                    }
                }
            }
        }

        // --- Part 3: Build Angular Springs (Enforce CCW Winding) ---
        var processedTriplets = new HashSet<string>();
        Vector2I[] hexNeighborDirections = new Vector2I[]
        {
            new Vector2I(1, 0),  new Vector2I(1, -1),  new Vector2I(0, -1),
            new Vector2I(-1, 0), new Vector2I(-1, 1),  new Vector2I(0, 1)
        };

        foreach (var cellB_Data in data.Values)
        {
            PhysicsCell cellB = physicsCells[cellB_Data.HexPosition]; // Pivot

            for (int i = 0; i < 6; i++)
            {
                for (int j = i + 1; j < 6; j++)
                {
                    Vector2I posA_hex_initial = cellB_Data.HexPosition + hexNeighborDirections[i];
                    Vector2I posC_hex_initial = cellB_Data.HexPosition + hexNeighborDirections[j];

                    if (physicsCells.TryGetValue(posA_hex_initial, out PhysicsCell cellA_initial) &&
                        physicsCells.TryGetValue(posC_hex_initial, out PhysicsCell cellC_initial))
                    {
                        Vector2I diff = posA_hex_initial - posC_hex_initial;
                        float hexDistance = (Mathf.Abs(diff.X) + Mathf.Abs(diff.Y) + Mathf.Abs(diff.X + diff.Y)) / 2.0f;

                        if (hexDistance == 1)
                        {
                            PhysicsCell cellA = cellA_initial;
                            PhysicsCell cellC = cellC_initial;

                            // Winding order check via integer cross-product
                            Vector2I vBA_hex = cellA.HexPosition - cellB.HexPosition;
                            Vector2I vBC_hex = cellC.HexPosition - cellB.HexPosition;

                            if ((vBA_hex.X * vBC_hex.Y - vBA_hex.Y * vBC_hex.X) < 0)
                            {
                                var temp = cellA;
                                cellA = cellC;
                                cellC = temp;
                            }

                            var ids = new List<int> { cellA.ID, cellB.ID, cellC.ID };
                            ids.Sort();
                            string key = $"{ids[0]}-{ids[1]}-{ids[2]}";

                            if (!processedTriplets.Contains(key))
                            {
                                float unbendA = cellA.Properties.Unbend;
                                float unbendB = cellB.Properties.Unbend;
                                float unbendC = cellC.Properties.Unbend;

                                float averageUnbend = (unbendA + unbendB + unbendC) / 3.0f;
                                float effectiveUnbend = averageUnbend * creature.GlobalUnbendMultiplier;

                                Vector2 vBA_final = cellA.LocalBlueprintPosition - cellB.LocalBlueprintPosition;
                                Vector2 vBC_final = cellC.LocalBlueprintPosition - cellB.LocalBlueprintPosition;
                                float restingAngle = Mathf.Atan2(vBA_final.Cross(vBC_final), vBA_final.Dot(vBC_final));

                                creature.AddAngularSpring(cellA, cellB, cellC, effectiveUnbend, restingAngle);
                                processedTriplets.Add(key);
                            }
                        }
                    }
                }
            }
        }
    }
}