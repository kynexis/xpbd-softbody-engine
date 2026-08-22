using System;
using System.Collections.Generic;
using Godot;

namespace SpaceSurvival.Core;

public class ClusterDataStore
{
    public int Capacity { get; private set; }
    public int Count { get; private set; }

    public int[] CellIndices;
    public Vector2[] LocalRestOffset;

    public int[] ClusterOffset;
    public int[] ClusterSize;

    public ClusterDataStore(int initialClusterCapacity = 8192, int initialCellCapacity = 65536)
    {
        Capacity = initialClusterCapacity;
        CellIndices = new int[initialCellCapacity];
        LocalRestOffset = new Vector2[initialCellCapacity];

        ClusterOffset = new int[initialClusterCapacity];
        ClusterSize = new int[initialClusterCapacity];
    }

    public void Clear() => Count = 0;

    public void AddCluster(IReadOnlyList<int> clusterCells, CellDataStore cells)
    {
        int numCells = clusterCells.Count;
        if (numCells <= 2) return;

        Vector2 comRest = Vector2.Zero;
        float totalMass = 0f;

        for (int i = 0; i < numCells; i++)
        {
            int cellIdx = clusterCells[i];
            float m = cells.Mass[cellIdx];
            comRest += cells.LocalBlueprintPosition[cellIdx] * m;
            totalMass += m;
        }

        if (totalMass <= 0.0001f) return;
        comRest /= totalMass;

        int currentCellOffset = Count > 0 ? ClusterOffset[Count - 1] + ClusterSize[Count - 1] : 0;
        int requiredCellCapacity = currentCellOffset + numCells;

        if (requiredCellCapacity > CellIndices.Length)
        {
            int newCap = Math.Max(CellIndices.Length * 2, requiredCellCapacity);
            Array.Resize(ref CellIndices, newCap);
            Array.Resize(ref LocalRestOffset, newCap);
        }

        if (Count >= Capacity)
        {
            int newCap = Capacity * 2;
            Array.Resize(ref ClusterOffset, newCap);
            Array.Resize(ref ClusterSize, newCap);
            Capacity = newCap;
        }

        int clusterIdx = Count;
        ClusterOffset[clusterIdx] = currentCellOffset;
        ClusterSize[clusterIdx] = numCells;

        for (int i = 0; i < numCells; i++)
        {
            int cellIdx = clusterCells[i];
            int bufferIdx = currentCellOffset + i;

            CellIndices[bufferIdx] = cellIdx;
            LocalRestOffset[bufferIdx] = cells.LocalBlueprintPosition[cellIdx] - comRest;
        }

        Count++;
    }

    public void RemoveInvalidClusters(HashSet<int> validSet)
    {
        if (Count == 0) return;

        int writeClusterIdx = 0;
        int writeCellOffset = 0;

        for (int c = 0; c < Count; c++)
        {
            int readOffset = ClusterOffset[c];
            int size = ClusterSize[c];

            bool isValid = true;
            for (int i = 0; i < size; i++)
            {
                if (!validSet.Contains(CellIndices[readOffset + i]))
                {
                    isValid = false;
                    break;
                }
            }

            if (isValid)
            {
                if (writeClusterIdx != c || writeCellOffset != readOffset)
                {
                    for (int i = 0; i < size; i++)
                    {
                        CellIndices[writeCellOffset + i] = CellIndices[readOffset + i];
                        LocalRestOffset[writeCellOffset + i] = LocalRestOffset[readOffset + i];
                    }
                }

                ClusterOffset[writeClusterIdx] = writeCellOffset;
                ClusterSize[writeClusterIdx] = size;

                writeClusterIdx++;
                writeCellOffset += size;
            }
        }

        Count = writeClusterIdx;
    }

    public void RemapCellIndex(int oldIndex, int newIndex)
    {
        if (Count == 0) return;
        int totalCells = ClusterOffset[Count - 1] + ClusterSize[Count - 1];

        for (int i = 0; i < totalCells; i++)
        {
            if (CellIndices[i] == oldIndex)
            {
                CellIndices[i] = newIndex;
            }
        }
    }
}