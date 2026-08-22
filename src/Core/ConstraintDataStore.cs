using System;

namespace SpaceSurvival.Core;

public class ConstraintDataStore
{
    public int Capacity { get; private set; }
    public int Count { get; set; } = 0;

    public int[] CellAIndex;
    public int[] CellBIndex;
    public int[] CellCIndex;
    public float[] RestAngle;
    public float[] BaseStiffness;

    public ConstraintDataStore(int initialCapacity = 65536)
    {
        Capacity = initialCapacity;
        CellAIndex = new int[initialCapacity];
        CellBIndex = new int[initialCapacity];
        CellCIndex = new int[initialCapacity];
        RestAngle = new float[initialCapacity];
        BaseStiffness = new float[initialCapacity];
    }

    public void EnsureCapacity(int requiredCount)
    {
        if (requiredCount <= Capacity) return;

        int newCapacity = Math.Max(Capacity * 2, requiredCount);
        Array.Resize(ref CellAIndex, newCapacity);
        Array.Resize(ref CellBIndex, newCapacity);
        Array.Resize(ref CellCIndex, newCapacity);
        Array.Resize(ref RestAngle, newCapacity);
        Array.Resize(ref BaseStiffness, newCapacity);
        Capacity = newCapacity;
    }

    public int AddConstraint(int cellA, int cellB, int cellC, float restAngle, float baseStiffness)
    {
        EnsureCapacity(Count + 1);
        int idx = Count;

        CellAIndex[idx] = cellA;
        CellBIndex[idx] = cellB;
        CellCIndex[idx] = cellC;
        RestAngle[idx] = restAngle;
        BaseStiffness[idx] = baseStiffness;

        Count++;
        return idx;
    }

    public void RemapCellIndex(int oldIndex, int newIndex)
    {
        for (int i = 0; i < Count; i++)
        {
            if (CellAIndex[i] == oldIndex) CellAIndex[i] = newIndex;
            if (CellBIndex[i] == oldIndex) CellBIndex[i] = newIndex;
            if (CellCIndex[i] == oldIndex) CellCIndex[i] = newIndex;
        }
    }

    public void RemoveConstraintAtSwapPop(int indexToRemove)
    {
        int lastIndex = Count - 1;
        if (indexToRemove < lastIndex)
        {
            CellAIndex[indexToRemove] = CellAIndex[lastIndex];
            CellBIndex[indexToRemove] = CellBIndex[lastIndex];
            CellCIndex[indexToRemove] = CellCIndex[lastIndex];
            RestAngle[indexToRemove] = RestAngle[lastIndex];
            BaseStiffness[indexToRemove] = BaseStiffness[lastIndex];
        }
        Count--;
    }
}
