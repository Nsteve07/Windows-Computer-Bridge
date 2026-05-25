using System.Text.Json.Nodes;

namespace WindowsComputerBridge;

internal interface IInputGenerator
{
	JsonObject Click(int x, int y, string button, int clicks, string backend = "sendinput_absolute", nint? targetHwnd = null);

	void Drag(int x1, int y1, int x2, int y2, int steps);

	void TouchDrag(int x1, int y1, int x2, int y2, int steps);

	void TypeText(string text, nint? targetHwnd = null);

	void Hotkey(string keys, nint? targetHwnd = null);

	void Scroll(int amount, nint? targetHwnd = null);

	void TargetedScroll(int amount, nint hwnd);

	JsonObject MeasureNoopLatency();
}
