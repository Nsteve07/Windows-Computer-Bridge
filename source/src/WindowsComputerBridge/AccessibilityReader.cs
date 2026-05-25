using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;

namespace WindowsComputerBridge;

internal static class AccessibilityReader
{
	public static List<JsonNode?> ReadActiveWindow(int maxDepth, int maxElements)
	{
		return ReadWindow(DesktopState.GetActiveWindow(), maxDepth, maxElements);
	}

	public static List<JsonNode?> ReadWindow(ActiveWindowInfo? window, int maxDepth, int maxElements)
	{
		List<JsonNode> list = new List<JsonNode>();
		if ((object)window == null || window.Handle == IntPtr.Zero)
		{
			return list;
		}
		try
		{
			Walk(AutomationElement.FromHandle(window.Handle), 0, Math.Max(0, maxDepth), Math.Max(1, maxElements), list);
		}
		catch (Exception ex)
		{
			list.Add(new JsonObject { ["error"] = ex.Message });
		}
		return list;
	}

	private static void Walk(AutomationElement element, int depth, int maxDepth, int maxElements, List<JsonNode?> output)
	{
		if (output.Count >= maxElements)
		{
			return;
		}
		output.Add(ElementJson(element, depth));
		if (depth >= maxDepth)
		{
			return;
		}
		AutomationElementCollection automationElementCollection;
		try
		{
			automationElementCollection = element.FindAll(TreeScope.Children, System.Windows.Automation.Condition.TrueCondition);
		}
		catch
		{
			return;
		}
		foreach (AutomationElement item in automationElementCollection)
		{
			if (output.Count >= maxElements)
			{
				break;
			}
			Walk(item, depth + 1, maxDepth, maxElements, output);
		}
	}

	private static JsonObject ElementJson(AutomationElement element, int depth)
	{
		//IL_0009: Unknown result type (might be due to invalid IL or missing references)
		//IL_000e: Unknown result type (might be due to invalid IL or missing references)
		AutomationElement.AutomationElementInformation current = element.Current;
		Rect boundingRectangle = current.BoundingRectangle;
		return new JsonObject
		{
			["depth"] = depth,
			["name"] = Safe(current.Name),
			["controlType"] = Safe(current.ControlType?.ProgrammaticName),
			["automationId"] = Safe(current.AutomationId),
			["className"] = Safe(current.ClassName),
			["isEnabled"] = current.IsEnabled,
			["isOffscreen"] = current.IsOffscreen,
			["bounds"] = new JsonObject
			{
				["left"] = (int)Math.Round(boundingRectangle.Left),
				["top"] = (int)Math.Round(boundingRectangle.Top),
				["width"] = (int)Math.Round(boundingRectangle.Width),
				["height"] = (int)Math.Round(boundingRectangle.Height)
			}
		};
	}

	private static string Safe(string? value)
	{
		if (value != null)
		{
			if (value.Length > 300)
			{
				return value.Substring(0, 300);
			}
			return value;
		}
		return "";
	}
}
