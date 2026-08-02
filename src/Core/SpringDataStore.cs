using System;

namespace SpaceSurvival.Creatures.Physics;

public class SpringDataStore
{
    public int Capacity { get; private set; }
    public int Count { get; set; } = 0;

    public int[] CellAIndex;
    public int[] CellBIndex;
    public float[] RestingLength;
    public float[] BaseStiffness;
    public float[] Maturity;

    public SpringDataStore(int initialCapacity = 32768)
    {
        Capacity = initialCapacity;
        CellAIndex = new int[initialCapacity];
        CellBIndex = new int[initialCapacity];
        RestingLength = new float[initialCapacity];
        BaseStiffness = new float[initialCapacity];
        Maturity = new float[initialCapacity];
    }

    public void EnsureCapacity(int requiredCount)
    {
        if (requiredCount <= Capacity) return;

        int newCapacity = Math.Max(Capacity * 2, requiredCount);
        Array.Resize(ref CellAIndex, newCapacity);
        Array.Resize(ref CellBIndex, newCapacity);
        Array.Resize(ref RestingLength, newCapacity);
        Array.Resize(ref BaseStiffness, newCapacity);
        Array.Resize(ref Maturity, newCapacity);
        Capacity = newCapacity;
    }

    public int AddSpring(int cellA, int cellB, float restingLength, float baseStiffness, float maturity = 1.0f)
    {
        EnsureCapacity(Count + 1);
        int idx = Count;

        CellAIndex[idx] = cellA;
        CellBIndex[idx] = cellB;
        RestingLength[idx] = restingLength;
        BaseStiffness[idx] = baseStiffness;
        Maturity[idx] = maturity;

        Count++;
        return idx;
    }

    public void RemapCellIndex(int oldIndex, int newIndex)
    {
        for (int i = 0; i < Count; i++)
        {
            if (CellAIndex[i] == oldIndex) CellAIndex[i] = newIndex;
            if (CellBIndex[i] == oldIndex) CellBIndex[i] = newIndex;
        }
    }

    public void RemoveSpringAtSwapPop(int indexToRemove)
    {
        int lastIndex = Count - 1;
        if (indexToRemove < lastIndex)
        {
            CellAIndex[indexToRemove] = CellAIndex[lastIndex];
            CellBIndex[indexToRemove] = CellBIndex[lastIndex];
            RestingLength[indexToRemove] = RestingLength[lastIndex];
            BaseStiffness[indexToRemove] = BaseStiffness[lastIndex];
            Maturity[indexToRemove] = Maturity[lastIndex];
        }
        Count--;
    }
}