using System.Text.Json.Nodes;

namespace WindowsComputerBridge;

internal static class InputController
{
	private static readonly IInputGenerator Generator = new WindowsApiInputGenerator();

	public static JsonObject Click(int x, int y, string button, int clicks, string backend = "sendinput_absolute", nint? targetHwnd = null)
	{
		return Generator.Click(x, y, button, clicks, backend, targetHwnd);
	}

	public static void Drag(int x1, int y1, int x2, int y2, int steps)
	{
		Generator.Drag(x1, y1, x2, y2, steps);
	}

	public static void TouchDrag(int x1, int y1, int x2, int y2, int steps)
	{
		Generator.TouchDrag(x1, y1, x2, y2, steps);
	}

	public static void TypeText(string text, nint? targetHwnd = null)
	{
		Generator.TypeText(text, targetHwnd);
	}

	public static void Hotkey(string keys, nint? targetHwnd = null)
	{
		Generator.Hotkey(keys, targetHwnd);
	}

	public static void Scroll(int amount, nint? targetHwnd = null)
	{
		Generator.Scroll(amount, targetHwnd);
	}

	public static void TargetedScroll(int amount, nint hwnd)
	{
		Generator.TargetedScroll(amount, hwnd);
	}

	public static JsonObject MeasureNoopLatency()
	{
		return Generator.MeasureNoopLatency();
	}
}
