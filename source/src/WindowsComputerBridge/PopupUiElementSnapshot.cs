using System.Windows.Automation;

namespace WindowsComputerBridge;

internal sealed class PopupUiElementSnapshot
{
	public string ElementId { get; init; } = "";

	public string Name { get; init; } = "";

	public string AutomationId { get; init; } = "";

	public string ControlType { get; init; } = "";

	public string ClassName { get; init; } = "";

	public string Source { get; init; } = "uia";

	public double Confidence { get; init; } = 1.0;

	public bool IsEnabled { get; init; }

	public bool IsOffscreen { get; init; }

	public int Depth { get; init; }

	public NativeMethods.Rect Bounds { get; init; }

	public AutomationElement? Element { get; init; }
}
