namespace WindowsComputerBridge;

internal sealed record BridgePolicy
{
	public string InputMode { get; init; } = "allow_with_audit";

	public string ApprovalPhrase { get; init; } = "APROBADO";

	public bool AllowAutonomousSessions { get; init; } = true;

	public int DefaultAutonomousActionBudget { get; init; } = 250;

	public int DefaultAutonomousMinutes { get; init; } = 30;

	public int MaxTypedTextLogChars { get; init; }

	public int MaxUiElements { get; init; } = 300;

	public int MaxTreeDepth { get; init; } = 4;

	public string[] BlockedWindowTitleContains { get; init; } = new string[6] { "Credential", "Credentials", "Contraseña", "Password", "Windows Security", "Seguridad de Windows" };

	public string[] BlockedProcesses { get; init; } = new string[] { "powershell", "cmd", "wsl", "regedit", "taskmgr", "mmc", "bash" };

	public string[] SensitiveDomains { get; init; } = new string[] { "aws.amazon.com", "console.cloud.google.com", "portal.azure.com", "github.com/settings" };
}
