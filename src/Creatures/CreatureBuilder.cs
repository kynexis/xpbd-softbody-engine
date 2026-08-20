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

    public static void CalculateCellSteeringWeights(Creature creature, CellDataStore cells)
    {
        if (creature.CellIndices.Count == 0) return;

        Vector2 blueprintForward = Vector2.Up;

        float minDot = float.MaxValue;
        float maxDot = float.MinValue;

        for (int i = 0; i < creature.CellIndices.Count; i++)
        {
            int idx = creature.CellIndices[i];
            float dot = cells.LocalBlueprintPosition[idx].Dot(blueprintForward);
            if (dot < minDot) minDot = dot;
            if (dot > maxDot) maxDot = dot;
        }

        float range = maxDot - minDot;

        if (range < 0.001f)
        {
            for (int i = 0; i < creature.CellIndices.Count; i++)
            {
                cells.SteeringWeight[creature.CellIndices[i]] = 1.0f;
            }

            return;
        }

        for (int i = 0; i < creature.CellIndices.Count; i++)
        {
            int idx = creature.CellIndices[i];
            float dot = cells.LocalBlueprintPosition[idx].Dot(blueprintForward);
            float normalizedPos = (dot - minDot) / range; // 0.0 at tail, 1.0 at head
            cells.SteeringWeight[idx] = Mathf.Lerp(0.10f, 2.0f, normalizedPos);
        }
    }

    public static void BuildCreatureFromData(Creature creature, Dictionary<Vector2I, CellData> data,
        CellDataStore cells, SpringDataStore springs)
    {
        if (data == null || data.Count == 0) return;

        creature.OriginalBlueprint = new Dictionary<Vector2I, CellData>(data);

        var cellIndicesMap = new Dictionary<Vector2I, int>();
        var connectionCounts = new Dictionary<int, int>();

        Vector2I[] hexNeighborDirections =
        {
            new(1, 0), new(-1, 0),
            new(0, 1), new(0, -1),
            new(1, -1), new(-1, 1)
        };

        // --- Part 1: Instantiate Physics Cells into CellDataStore ---
        foreach (CellData cellData in data.Values)
        {
            CellTypeProperties props = CellProperties.Properties[cellData.Type];
            Vector2 perfectBlueprintPos = HexGrid.HexToWorld(cellData.HexPosition);

            int cellIdx = cells.AddCell(Vector2.Zero, perfectBlueprintPos, cellData.HexPosition, cellData.Type, props,
                creature.CreatureId);

            cells.Mass[cellIdx] *= creature.GlobalMassMultiplier;
            cells.InvMass[cellIdx] = cells.Mass[cellIdx] > 0f ? 1.0f / cells.Mass[cellIdx] : 0f;
            cells.Radius[cellIdx] *= creature.GlobalRadiusMultiplier;

            creature.CellIndices.Add(cellIdx);
            creature.CellIndexSet.Add(cellIdx);

            cellIndicesMap[cellData.HexPosition] = cellIdx;
            connectionCounts[cellIdx] = 0;
        }

        // --- Part 1B: Detect 2-Ring Surface Shell ---
        var ring1Hexes = new HashSet<Vector2I>();

        foreach (CellData cellData in data.Values)
        {
            int neighborCount = 0;
            foreach (var dir in hexNeighborDirections)
            {
                if (cellIndicesMap.ContainsKey(cellData.HexPosition + dir))
                {
                    neighborCount++;
                }
            }

            if (neighborCount < 6)
            {
                ring1Hexes.Add(cellData.HexPosition);
            }
        }

        foreach (CellData cellData in data.Values)
        {
            int cellIdx = cellIndicesMap[cellData.HexPosition];

            if (ring1Hexes.Contains(cellData.HexPosition))
            {
                cells.IsSurfaceCell[cellIdx] = true;
                continue;
            }

            bool isRing2 = false;
            foreach (var dir in hexNeighborDirections)
            {
                if (ring1Hexes.Contains(cellData.HexPosition + dir))
                {
                    isRing2 = true;
                    break;
                }
            }

            cells.IsSurfaceCell[cellIdx] = isRing2;
        }

        // --- Part 1C: Center Blueprint Positions ---
        Vector2 blueprintCenter = Vector2.Zero;
        for (int i = 0; i < creature.CellIndices.Count; i++)
        {
            blueprintCenter += cells.LocalBlueprintPosition[creature.CellIndices[i]];
        }

        blueprintCenter /= creature.CellIndices.Count;

        for (int i = 0; i < creature.CellIndices.Count; i++)
        {
            int idx = creature.CellIndices[i];
            cells.Position[idx] = cells.LocalBlueprintPosition[idx] - blueprintCenter;
            cells.PreviousPosition[idx] = cells.Position[idx];
        }

        CalculateCellSteeringWeights(creature, cells);

        // --- Part 2: Build Primary 1st-Neighbor Springs (Axial Rigidity on Thin Chains) ---
        var processedPairs = new HashSet<long>();

        foreach (CellData cellDataA in data.Values)
        {
            Vector2I posA = cellDataA.HexPosition;
            int cellA = cellIndicesMap[posA];
            CellTypeProperties propsA = CellProperties.Properties[cells.Type[cellA]];

            foreach (Vector2I dir in hexNeighborDirections)
            {
                Vector2I posB = posA + dir;
                if (cellIndicesMap.TryGetValue(posB, out int cellB))
                {
                    long pairKey = GetPairKey(cellA, cellB);
                    if (processedPairs.Contains(pairKey)) continue;

                    CellTypeProperties propsB = CellProperties.Properties[cells.Type[cellB]];

                    if (connectionCounts[cellA] < propsA.Max_connections &&
                        connectionCounts[cellB] < propsB.Max_connections)
                    {
                        // Boost axial stiffness on thin chains so segment lengths A-B cannot compress under impact
                        float chainBoost = 1.0f;
                        int minConn = Mathf.Min(connectionCounts[cellA], connectionCounts[cellB]);
                        if (minConn <= 2) chainBoost = 15.0f;

                        float baseStiffness = (propsA.Stiffness + propsB.Stiffness) / 2.0f;
                        float effectiveStiffness = baseStiffness * creature.GlobalStiffnessMultiplier * chainBoost;

                        float restingLength = cells.LocalBlueprintPosition[cellA]
                            .DistanceTo(cells.LocalBlueprintPosition[cellB]);

                        creature.AddSpring(cellA, cellB, restingLength, effectiveStiffness, springs);
                        connectionCounts[cellA]++;
                        connectionCounts[cellB]++;
                        processedPairs.Add(pairKey);
                    }
                }
            }
        }

        // --- Part 3: Build 2nd-Neighbor Cross-Bracing Springs ---
        foreach (var cellB_Data in data.Values)
        {
            int cellB = cellIndicesMap[cellB_Data.HexPosition];

            List<int> validNeighbors = new List<int>();
            foreach (var dir in hexNeighborDirections)
            {
                if (cellIndicesMap.TryGetValue(cellB_Data.HexPosition + dir, out int nCell))
                {
                    validNeighbors.Add(nCell);
                }
            }

            for (int i = 0; i < validNeighbors.Count; i++)
            {
                for (int j = i + 1; j < validNeighbors.Count; j++)
                {
                    int cellA = validNeighbors[i];
                    int cellC = validNeighbors[j];

                    if (creature.AreCellsConnected(cellA, cellC)) continue;

                    long pairKey = GetPairKey(cellA, cellC);
                    if (processedPairs.Contains(pairKey)) continue;

                    float unbendA = CellProperties.Properties[cells.Type[cellA]].Unbend;
                    float unbendC = CellProperties.Properties[cells.Type[cellC]].Unbend;
                    float averageUnbend = (unbendA + unbendC) / 2.0f;

                    // Boost 2nd-neighbor cross bracing on thin chains to form an internal triangular spine
                    float chainBoost = 1.0f;
                    int minConn = Mathf.Min(connectionCounts[cellA], connectionCounts[cellC]);
                    if (minConn <= 3) chainBoost = 20.0f;

                    float effectiveStiffness = averageUnbend * creature.GlobalUnbendMultiplier * chainBoost;
                    float restingLength = cells.LocalBlueprintPosition[cellA]
                        .DistanceTo(cells.LocalBlueprintPosition[cellC]);

                    creature.AddSpring(cellA, cellC, restingLength, effectiveStiffness, springs);
                    processedPairs.Add(pairKey);
                }
            }
        }

        // --- Part 4: Build 3rd & 4th-Neighbor Vertebral Spine Beam Springs ---
        for (int i = 0; i < creature.CellIndices.Count; i++)
        {
            int cellA = creature.CellIndices[i];
            Vector2I posA = cells.HexPosition[cellA];

            foreach (Vector2I dir in hexNeighborDirections)
            {
                int[] hopDistances = { 3, 4 };

                foreach (int hops in hopDistances)
                {
                    Vector2I posD = posA + (dir * hops);

                    if (cellIndicesMap.TryGetValue(posD, out int cellD))
                    {
                        if (creature.AreCellsConnected(cellA, cellD)) continue;

                        long pairKey = GetPairKey(cellA, cellD);
                        if (processedPairs.Contains(pairKey)) continue;

                        float unbendA = CellProperties.Properties[cells.Type[cellA]].Unbend;
                        float unbendD = CellProperties.Properties[cells.Type[cellD]].Unbend;
                        float averageUnbend = (unbendA + unbendD) / 2.0f;

                        float chainBoost = 1.0f;
                        int minConn = Mathf.Min(connectionCounts[cellA], connectionCounts[cellD]);
                        if (minConn <= 2) chainBoost = 10.0f;

                        float hopMultiplier = (hops == 3) ? 0.70f : 0.40f;
                        float effectiveStiffness =
                            averageUnbend * creature.GlobalUnbendMultiplier * hopMultiplier * chainBoost;
                        float restingLength = cells.LocalBlueprintPosition[cellA]
                            .DistanceTo(cells.LocalBlueprintPosition[cellD]);

                        creature.AddSpring(cellA, cellD, restingLength, effectiveStiffness, springs);
                        processedPairs.Add(pairKey);
                    }
                }
            }
        }

        // --- Part 5: Build Angular Hinge Constraints for Thin Chains (<= 2 neighbors) ---
        creature.AngularConstraints.Clear();
        var createdAngularTriples = new HashSet<long>();

        foreach (CellData cellDataB in data.Values)
        {
            int cellB = cellIndicesMap[cellDataB.HexPosition];

            List<int> validNeighbors = new List<int>();
            foreach (var dir in hexNeighborDirections)
            {
                if (cellIndicesMap.TryGetValue(cellDataB.HexPosition + dir, out int nCell))
                {
                    validNeighbors.Add(nCell);
                }
            }

            for (int i = 0; i < validNeighbors.Count; i++)
            {
                for (int j = i + 1; j < validNeighbors.Count; j++)
                {
                    int cellA = validNeighbors[i];
                    int cellC = validNeighbors[j];

                    if (connectionCounts[cellA] <= 2 || connectionCounts[cellB] <= 2 || connectionCounts[cellC] <= 2)
                    {
                        long tripleKey = GetTripleKey(cellA, cellB, cellC);
                        if (createdAngularTriples.Contains(tripleKey)) continue;

                        Vector2 posA = cells.LocalBlueprintPosition[cellA];
                        Vector2 posB = cells.LocalBlueprintPosition[cellB];
                        Vector2 posC = cells.LocalBlueprintPosition[cellC];

                        Vector2 u = posA - posB;
                        Vector2 v = posC - posB;

                        if (u.LengthSquared() < 0.0001f || v.LengthSquared() < 0.0001f) continue;

                        float restAngle = u.AngleTo(v);

                        float unbendA = CellProperties.Properties[cells.Type[cellA]].Unbend;
                        float unbendB = CellProperties.Properties[cells.Type[cellB]].Unbend;
                        float unbendC = CellProperties.Properties[cells.Type[cellC]].Unbend;
                        float avgUnbend = (unbendA + unbendB + unbendC) / 3.0f;
                        
                        float rootAnchorBoost = 1.0f;
                        
                        if ((connectionCounts[cellB] >= 3 && (connectionCounts[cellA] <= 2 || connectionCounts[cellC] <= 2)))
                        {
                            rootAnchorBoost = 25.0f;
                        }
                        
                        float stiffness = avgUnbend * creature.GlobalUnbendMultiplier * rootAnchorBoost;

                        creature.AngularConstraints.Add(new AngularConstraint(cellA, cellB, cellC, restAngle, stiffness));
                        createdAngularTriples.Add(tripleKey);
                    }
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

    private static long GetTripleKey(int cellA, int cellB, int cellC)
    {
        int minAC = (cellA < cellC) ? cellA : cellC;
        int maxAC = (cellA < cellC) ? cellC : cellA;
        return ((long)cellB * 73856093L) ^ ((long)minAC * 19349663L) ^ ((long)maxAC * 83492791L);
    }
}