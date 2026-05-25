using System.Collections.Generic;

namespace WindowsComputerBridge;

internal sealed class PopupBlockerSnapshot
{
	public string Id { get; init; } = "";

	public ActiveWindowInfo Window { get; init; }

	public string Type { get; init; } = "unknown_overlay";

	public string Intent { get; init; } = "unknown";

	public string Severity { get; init; } = "non_blocking";

	public string Risk { get; init; } = "unknown";

	public double Confidence { get; init; }

	public string Reason { get; init; } = "";

	public string Text { get; init; } = "";

	public List<PopupUiElementSnapshot> Elements { get; init; } = new List<PopupUiElementSnapshot>();

	public List<PopupActionSnapshot> Actions { get; init; } = new List<PopupActionSnapshot>();
}
