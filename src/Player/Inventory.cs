using System;
using System.Collections.Generic;

namespace SpaceSurvival.Player;

public enum ItemType : ushort
{
    None = 0,
    RockChunk = 1,
    GoldOre = 2,
    IronIngot = 3,
    FuelCell = 4
}

public struct InventorySlot
{
    public ItemType Item;
    public int Quantity;
    public int MaxStack;

    public bool IsEmpty => Item == ItemType.None || Quantity <= 0;

    public InventorySlot(ItemType item, int quantity, int maxStack = 64)
    {
        Item = item;
        Quantity = quantity;
        MaxStack = maxStack;
    }
}

public class Inventory
{
    public int SlotCount { get; }
    private readonly InventorySlot[] _slots;

    public Inventory(int slotCount = 16)
    {
        SlotCount = slotCount;
        _slots = new InventorySlot[slotCount];
    }

    public InventorySlot GetSlot(int index) => _slots[index];

    public bool AddItem(ItemType item, int amount = 1)
    {
        if (item == ItemType.None || amount <= 0) return false;

        // 1. Try stacking into existing non-full slots
        for (int i = 0; i < SlotCount; i++)
        {
            if (_slots[i].Item == item && _slots[i].Quantity < _slots[i].MaxStack)
            {
                int spaceLeft = _slots[i].MaxStack - _slots[i].Quantity;
                int addAmount = Math.Min(amount, spaceLeft);

                _slots[i].Quantity += addAmount;
                amount -= addAmount;

                if (amount <= 0) return true;
            }
        }

        // 2. Put remainder into empty slot
        for (int i = 0; i < SlotCount; i++)
        {
            if (_slots[i].IsEmpty)
            {
                int maxStack = 64;
                int addAmount = Math.Min(amount, maxStack);

                _slots[i] = new InventorySlot(item, addAmount, maxStack);
                amount -= addAmount;

                if (amount <= 0) return true;
            }
        }

        return amount <= 0; // Returns true if all items were stored
    }

    public bool RemoveItem(ItemType item, int amount = 1)
    {
        for (int i = 0; i < SlotCount; i++)
        {
            if (_slots[i].Item == item)
            {
                if (_slots[i].Quantity > amount)
                {
                    _slots[i].Quantity -= amount;
                    return true;
                }
                else if (_slots[i].Quantity == amount)
                {
                    _slots[i] = default;
                    return true;
                }
            }
        }
        return false;
    }

    public int GetItemCount(ItemType item)
    {
        int total = 0;
        for (int i = 0; i < SlotCount; i++)
        {
            if (_slots[i].Item == item) total += _slots[i].Quantity;
        }
        return total;
    }
}