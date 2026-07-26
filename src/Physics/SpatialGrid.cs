using Godot;
using System.Collections.Generic;

public class SpatialGrid
{
	private Dictionary<int, List<PhysicsCell>> grid = new Dictionary<int, List<PhysicsCell>>();
	private int cellSize;

	// We choose a cell size for our grid. A good size is usually 2x the radius of our objects.
	public SpatialGrid(int size)
	{
		cellSize = size;
	}

	// Creates a unique key for each grid cell based on its integer coordinates.
	private int GetHash(int x, int y)
	{
		// A common hashing function for 2D integer coordinates.
		// The large prime numbers help distribute the keys more evenly.
		return x * 92837111 ^ y * 689287499;
	}

	public void RegisterCell(PhysicsCell cell)
	{
		// Convert the cell's world position into integer grid coordinates
		int gridX = (int)(cell.Position.X / cellSize);
		int gridY = (int)(cell.Position.Y / cellSize);
		
		int key = GetHash(gridX, gridY);

		if (!grid.ContainsKey(key))
		{
			grid[key] = new List<PhysicsCell>();
		}
		grid[key].Add(cell);
	}

	public IEnumerable<PhysicsCell> GetNearbyCellsEnumerable(PhysicsCell cell)
	{
		int gridX = (int)(cell.Position.X / cellSize);
		int gridY = (int)(cell.Position.Y / cellSize);

		for (int x = gridX - 1; x <= gridX + 1; x++)
		{
			for (int y = gridY - 1; y <= gridY + 1; y++)
			{
				int key = GetHash(x, y);
				if (grid.ContainsKey(key))
				{
					foreach (var neighbor in grid[key])
					{
						yield return neighbor;
					}
				}
			}
		}
	}

	public void Clear()
	{
		grid.Clear();
	}
}
