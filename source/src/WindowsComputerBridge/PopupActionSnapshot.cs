namespace WindowsComputerBridge;

internal sealed class PopupActionSnapshot
{
	public string Id { get; init; } = "";

	public string Intent { get; init; } = "";

	public string Label { get; init; } = "";

	public string Risk { get; init; } = "unknown";

	public bool RequiresTaskContext { get; init; }

	public bool Blocked { get; init; }

	public string Reason { get; init; } = "";

	public PopupUiElementSnapshot? Element { get; init; }
}
