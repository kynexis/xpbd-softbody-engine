using System;
using Godot;

namespace SpaceSurvival.Core;

public class CellDataStore
{
    public int Capacity { get; private set; }
    public int Count { get; set; } = 0;

    // --- HOT PHYSICS (480 Hz Substep Loop) ---
    public Vector2[] Position;
    public Vector2[] PreviousPosition;
    public Vector2[] Velocity;
    public Vector2[] Acceleration;
    public Vector2[] Orientation;
    public float[] Mass;
    public float[] InvMass;          // Precomputed 1.0f / Mass
    public float[] Radius;
    public float[] SteeringWeight;
    public bool[] IsSurfaceCell;
    public bool[] IsSevered;

    // --- WARM SYSTEMS (120 Hz Frame Loop) ---
    public float[] Health;
    public float[] Temperature;
    public float[] Voltage;
    public float[] DamageCooldownTimer;
    public float[] HealthDelta;
    public float[] TemperatureDelta;
    public float[] VoltageDelta;
    public float[] BiomassConductivity;
    public float[] HeatConductivity;
    public float[] MaxBiomassStorage;
    public float[] HeatCapacity;

    // --- COLD METADATA & BLUEPRINT ---
    public int[] ParentCreatureId;
    public Vector2I[] HexPosition;
    public CellType[] Type;
    public Vector2[] LocalBlueprintPosition;
    public Vector2[] LocalCurl;

    // --- NEIGHBOR CACHE (1st-ring hex neighbors, global cell indices) ---
    public byte[] NeighborCount;
    public int[] Neighbors;          // Cell i: Neighbors[i*6 .. i*6 + NeighborCount[i]]

    public CellDataStore(int initialCapacity = 8192)
    {
        Capacity = initialCapacity;
        AllocateArrays(initialCapacity);
    }

    private void AllocateArrays(int capacity)
    {
        Position = new Vector2[capacity];
        PreviousPosition = new Vector2[capacity];
        Velocity = new Vector2[capacity];
        Acceleration = new Vector2[capacity];
        Orientation = new Vector2[capacity];
        Mass = new float[capacity];
        InvMass = new float[capacity];
        Radius = new float[capacity];
        SteeringWeight = new float[capacity];
        IsSurfaceCell = new bool[capacity];
        IsSevered = new bool[capacity];

        Health = new float[capacity];
        Temperature = new float[capacity];
        Voltage = new float[capacity];
        DamageCooldownTimer = new float[capacity];
        HealthDelta = new float[capacity];
        TemperatureDelta = new float[capacity];
        VoltageDelta = new float[capacity];
        BiomassConductivity = new float[capacity];
        HeatConductivity = new float[capacity];
        MaxBiomassStorage = new float[capacity];
        HeatCapacity = new float[capacity];

        ParentCreatureId = new int[capacity];
        HexPosition = new Vector2I[capacity];
        Type = new CellType[capacity];
        LocalBlueprintPosition = new Vector2[capacity];
        LocalCurl = new Vector2[capacity];

        NeighborCount = new byte[capacity];
        Neighbors = new int[capacity * 6];
    }

    public void EnsureCapacity(int requiredCount)
    {
        if (requiredCount <= Capacity) return;

        int newCapacity = Math.Max(Capacity * 2, requiredCount);
        
        Array.Resize(ref Position, newCapacity);
        Array.Resize(ref PreviousPosition, newCapacity);
        Array.Resize(ref Velocity, newCapacity);
        Array.Resize(ref Acceleration, newCapacity);
        Array.Resize(ref Orientation, newCapacity);
        Array.Resize(ref Mass, newCapacity);
        Array.Resize(ref InvMass, newCapacity);
        Array.Resize(ref Radius, newCapacity);
        Array.Resize(ref SteeringWeight, newCapacity);
        Array.Resize(ref IsSurfaceCell, newCapacity);
        Array.Resize(ref IsSevered, newCapacity);

        Array.Resize(ref Health, newCapacity);
        Array.Resize(ref Temperature, newCapacity);
        Array.Resize(ref Voltage, newCapacity);
        Array.Resize(ref DamageCooldownTimer, newCapacity);
        Array.Resize(ref HealthDelta, newCapacity);
        Array.Resize(ref TemperatureDelta, newCapacity);
        Array.Resize(ref VoltageDelta, newCapacity);
        Array.Resize(ref BiomassConductivity, newCapacity);
        Array.Resize(ref HeatConductivity, newCapacity);
        Array.Resize(ref MaxBiomassStorage, newCapacity);
        Array.Resize(ref HeatCapacity, newCapacity);

        Array.Resize(ref ParentCreatureId, newCapacity);
        Array.Resize(ref HexPosition, newCapacity);
        Array.Resize(ref Type, newCapacity);
        Array.Resize(ref LocalBlueprintPosition, newCapacity);
        Array.Resize(ref LocalCurl, newCapacity);

        Array.Resize(ref NeighborCount, newCapacity);
        Array.Resize(ref Neighbors, newCapacity * 6);

        Capacity = newCapacity;
    }

    public int AddCell(Vector2 startPos, Vector2 localBpPos, Vector2I hexPos, CellType type, CellTypeProperties props, int creatureId)
    {
        EnsureCapacity(Count + 1);
        int idx = Count;

        Position[idx] = startPos;
        PreviousPosition[idx] = startPos;
        Velocity[idx] = Vector2.Zero;
        Acceleration[idx] = Vector2.Zero;
        Orientation[idx] = Vector2.Right;
        
        Mass[idx] = props.Mass;
        InvMass[idx] = props.Mass > 0f ? 1.0f / props.Mass : 0f;
        Radius[idx] = props.Radius;
        SteeringWeight[idx] = 1.0f;
        IsSurfaceCell[idx] = false;
        IsSevered[idx] = false;

        Health[idx] = 1.0f;
        Temperature[idx] = 20.0f;
        Voltage[idx] = 0.0f;
        DamageCooldownTimer[idx] = 0.0f;
        HealthDelta[idx] = 0.0f;
        TemperatureDelta[idx] = 0.0f;
        VoltageDelta[idx] = 0.0f;
        BiomassConductivity[idx] = props.BiomassConductivity;
        HeatConductivity[idx] = props.HeatConductivity;
        MaxBiomassStorage[idx] = props.MaxBiomassStorage;
        HeatCapacity[idx] = props.HeatCapacity;

        ParentCreatureId[idx] = creatureId;
        HexPosition[idx] = hexPos;
        Type[idx] = type;
        LocalBlueprintPosition[idx] = localBpPos;
        LocalCurl[idx] = Vector2.Zero;

        NeighborCount[idx] = 0;

        Count++;
        return idx;
    }

    public void RemapCellIndex(int oldIndex, int newIndex)
    {
        for (int i = 0; i < Count; i++)
        {
            int baseOffset = i * 6;
            int neighborCount = NeighborCount[i];
            for (int n = 0; n < neighborCount; n++)
            {
                if (Neighbors[baseOffset + n] == oldIndex)
                {
                    Neighbors[baseOffset + n] = newIndex;
                }
            }
        }
    }

    public int RemoveAtSwapPop(int indexToRemove)
    {
        int lastIndex = Count - 1;
        if (indexToRemove < lastIndex)
        {
            Position[indexToRemove] = Position[lastIndex];
            PreviousPosition[indexToRemove] = PreviousPosition[lastIndex];
            Velocity[indexToRemove] = Velocity[lastIndex];
            Acceleration[indexToRemove] = Acceleration[lastIndex];
            Orientation[indexToRemove] = Orientation[lastIndex];
            Mass[indexToRemove] = Mass[lastIndex];
            InvMass[indexToRemove] = InvMass[lastIndex];
            Radius[indexToRemove] = Radius[lastIndex];
            SteeringWeight[indexToRemove] = SteeringWeight[lastIndex];
            IsSurfaceCell[indexToRemove] = IsSurfaceCell[lastIndex];
            IsSevered[indexToRemove] = IsSevered[lastIndex];

            Health[indexToRemove] = Health[lastIndex];
            Temperature[indexToRemove] = Temperature[lastIndex];
            Voltage[indexToRemove] = Voltage[lastIndex];
            DamageCooldownTimer[indexToRemove] = DamageCooldownTimer[lastIndex];
            BiomassConductivity[indexToRemove] = BiomassConductivity[lastIndex];
            HeatConductivity[indexToRemove] = HeatConductivity[lastIndex];
            MaxBiomassStorage[indexToRemove] = MaxBiomassStorage[lastIndex];
            HeatCapacity[indexToRemove] = HeatCapacity[lastIndex];

            ParentCreatureId[indexToRemove] = ParentCreatureId[lastIndex];
            HexPosition[indexToRemove] = HexPosition[lastIndex];
            Type[indexToRemove] = Type[lastIndex];
            LocalBlueprintPosition[indexToRemove] = LocalBlueprintPosition[lastIndex];
            LocalCurl[indexToRemove] = LocalCurl[lastIndex];

            NeighborCount[indexToRemove] = NeighborCount[lastIndex];
            int removeNeighborBase = indexToRemove * 6;
            int lastNeighborBase = lastIndex * 6;
            for (int n = 0; n < 6; n++)
            {
                Neighbors[removeNeighborBase + n] = Neighbors[lastNeighborBase + n];
            }
        }

        Count--;
        return lastIndex;
    }
}