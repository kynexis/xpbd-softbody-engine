using System;
using System.Collections.Generic;
using Godot;

namespace SpaceSurvival.Core;

public class ClusterDataStore
{
    public int Capacity { get; private set; }
    public int Count { get; private set; } // Total number of clusters in the world

    // Flat 1D buffer of cell indices for all clusters concatenated together
    public int[] CellIndices;
    
    // Precalculated static local blueprint offsets (BlueprintPos - comRest)
    public Vector2[] LocalRestOffset;

    // Per-cluster slice descriptors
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

    public void Clear()
    {
        Count = 0;
    }

    /// <summary>
    /// Adds a new cluster to the store and precalculates its static blueprint rest offsets
    /// </summary>
    public void AddCluster(IReadOnlyList<int> clusterCells, CellDataStore cells)
    {
        int numCells = clusterCells.Count;
        if (numCells <= 2) return;

        // 1. Calculate static rest Center of Mass for this cluster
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

        // 2. Reserve slice in flat 1D buffer
        int currentCellOffset = 0;
        if (Count > 0)
        {
            currentCellOffset = ClusterOffset[Count - 1] + ClusterSize[Count - 1];
        }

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

        // 3. Store cluster metadata and precalculate (LocalBlueprintPosition - comRest)
        int clusterIdx = Count;
        ClusterOffset[clusterIdx] = currentCellOffset;
        ClusterSize[clusterIdx] = numCells;

        for (int i = 0; i < numCells; i++)
        {
            int cellIdx = clusterCells[i];
            int bufferIdx = currentCellOffset + i;

            CellIndices[bufferIdx] = cellIdx;
            // Precalculate relative blueprint vector once! Never recalculated in physics loop!
            LocalRestOffset[bufferIdx] = cells.LocalBlueprintPosition[cellIdx] - comRest;
        }

        Count++;
    }
    
    /// <summary>
    /// Removes all clusters containing cell indices not in validSet (e.g., destroyed/severed cells)
    /// </summary>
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

    /// <summary>
    /// Updates cell index mappings after CellDataStore performs swap-pop removal
    /// </summary>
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