using System;
using System.Collections.Generic;

namespace WindowsComputerBridge;

internal static class TagStore
{
	private static readonly Dictionary<int, (int X, int Y)> Tags = new Dictionary<int, (int, int)>();

	public static int LastCount { get; private set; }

	public static void Clear()
	{
		Tags.Clear();
		LastCount = 0;
	}

	public static void AddTag(int index, int x, int y)
	{
		Tags[index] = (x, y);
		LastCount = Math.Max(LastCount, index);
	}

	public static (int X, int Y)? GetTag(int index)
	{
		if (!Tags.TryGetValue(index, out (int, int) value))
		{
			return null;
		}
		return value;
	}
}
