using System;
using System.Collections.Generic;
using Godot;
using SpaceSurvival.Core;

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

    public static void BuildCreatureFromData(Creature creature, Dictionary<Vector2I, CellData> data,
        CellDataStore cells, SpringDataStore springs, ConstraintDataStore constraints)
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
            cells.LocalBlueprintPosition[idx] -= blueprintCenter;
            cells.Position[idx] = cells.LocalBlueprintPosition[idx];
            cells.PreviousPosition[idx] = cells.Position[idx];
        }

        // --- Part 2: Build Primary 1st-Neighbor Distance Springs ONLY ---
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
                        float baseStiffness = (propsA.Stiffness + propsB.Stiffness) / 2.0f;
                        float effectiveStiffness = baseStiffness * creature.GlobalStiffnessMultiplier;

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

        // --- Part 3: Build Angular Hinge Constraints for Thin Chains (<= 2 neighbors) ---
        creature.ConstraintIndices.Clear();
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
                        float stiffness = avgUnbend * creature.GlobalUnbendMultiplier;

                        int constraintIdx = constraints.AddConstraint(cellA, cellB, cellC, restAngle, stiffness);
                        creature.ConstraintIndices.Add(constraintIdx);
                        createdAngularTriples.Add(tripleKey);
                    }
                }
            }
        }
        
        // --- Part 5: Cache 1st-Ring Hex Neighbors for O(N) Local Orientation Passes ---
        creature.CellNeighbors.Clear();

        for (int i = 0; i < creature.CellIndices.Count; i++)
        {
            int cellA = creature.CellIndices[i];
            Vector2I posA = cells.HexPosition[cellA];
            var neighbors = new List<int>();

            foreach (Vector2I dir in hexNeighborDirections)
            {
                Vector2I posB = posA + dir;
                if (cellIndicesMap.TryGetValue(posB, out int cellB))
                {
                    neighbors.Add(cellB);
                }
            }

            creature.CellNeighbors.Add(neighbors);
        }

        // --- Part 6: Build 1-Ring Hex Local Clusters for Segmented Shape Matching ---
        creature.Clusters.Clear();

        foreach (CellData centerCellData in data.Values)
        {
            int centerIdx = cellIndicesMap[centerCellData.HexPosition];
            var cluster = new List<int> { centerIdx };

            foreach (Vector2I dir in hexNeighborDirections)
            {
                Vector2I neighborHex = centerCellData.HexPosition + dir;
                if (cellIndicesMap.TryGetValue(neighborHex, out int neighborIdx))
                {
                    cluster.Add(neighborIdx);
                }
            }

            if (cluster.Count >= 3)
            {
                creature.Clusters.AddCluster(cluster, cells);
            }
        }
        // --- Part 7: Calculate Open-Side Curl Vectors ---
        creature.RecalculateLocalCurls(cells);
    }
    
    public static void CalculateAndStoreBlueprintCurls(
    IReadOnlyList<int> cellIndices, 
    IReadOnlyList<List<int>> cellNeighbors, 
    CellDataStore cells)
{
    int count = cellIndices.Count;
    if (count == 0) return;

    var existingHexes = new HashSet<Vector2I>();
    var cellIndexToLocalMap = new Dictionary<int, int>();

    for (int i = 0; i < count; i++)
    {
        int idx = cellIndices[i];
        existingHexes.Add(cells.HexPosition[idx]);
        cellIndexToLocalMap[idx] = i;
    }

    Vector2I[] hexNeighborDirections =
    {
        new(1, 0), new(-1, 0),
        new(0, 1), new(0, -1),
        new(1, -1), new(-1, 1)
    };

    var rawCurls = new Vector2[count];

    // 1. Calculate boundary open-sides curl vectors
    for (int i = 0; i < count; i++)
    {
        int cellIdx = cellIndices[i];
        Vector2I hexPos = cells.HexPosition[cellIdx];
        Vector2 openSum = Vector2.Zero;

        foreach (var dir in hexNeighborDirections)
        {
            Vector2I neighborHex = hexPos + dir;
            if (!existingHexes.Contains(neighborHex))
            {
                openSum += HexGrid.HexToWorld(dir);
            }
        }

        if (openSum.LengthSquared() > 0.0001f)
        {
            Vector2 outwardNormal = openSum.Normalized();
            rawCurls[i] = new Vector2(-outwardNormal.Y, outwardNormal.X);
        }
        else
        {
            rawCurls[i] = Vector2.Zero;
        }
    }

    // 2. Smooth / propagate to interior cells
    var smoothedCurls = new Vector2[count];
    int passes = 2;

    for (int pass = 0; pass < passes; pass++)
    {
        for (int i = 0; i < count; i++)
        {
            Vector2 sum = rawCurls[i];
            float weight = 1.0f;

            if (i < cellNeighbors.Count)
            {
                var neighbors = cellNeighbors[i];
                for (int n = 0; n < neighbors.Count; n++)
                {
                    int neighborCellIdx = neighbors[n];
                    if (cellIndexToLocalMap.TryGetValue(neighborCellIdx, out int neighborLocalIdx))
                    {
                        sum += rawCurls[neighborLocalIdx];
                        weight += 1.0f;
                    }
                }
            }

            smoothedCurls[i] = sum / weight;
        }

        Array.Copy(smoothedCurls, rawCurls, count);
    }

    // 3. Store directly into CellDataStore!
    for (int i = 0; i < count; i++)
    {
        int cellIdx = cellIndices[i];
        cells.LocalCurl[cellIdx] = rawCurls[i].LengthSquared() > 0.0001f 
            ? rawCurls[i].Normalized() 
            : Vector2.Zero;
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