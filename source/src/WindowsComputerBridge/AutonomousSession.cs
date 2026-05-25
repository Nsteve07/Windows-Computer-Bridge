using System;

namespace WindowsComputerBridge;

internal sealed class AutonomousSession
{
	public string SessionId { get; init; } = "";

	public DateTime StartedUtc { get; init; }

	public DateTime ExpiresUtc { get; init; }

	public int ActionBudget { get; init; }

	public int ActionsUsed { get; set; }

	public string EvidenceDir { get; init; } = "";

	public bool EvidenceRequired { get; init; } = true;

	public bool ScreenshotBeforeAfter { get; init; } = true;

	public string[] AllowedProcesses { get; init; } = new string[1] { "*" };

	public string[] AllowedTitleContains { get; init; } = Array.Empty<string>();

	public string[] AllowedActions { get; init; } = new string[15]
	{
		"click", "type_text", "hotkey", "scroll", "computer.click", "computer.type", "computer.hotkey", "computer.scroll", "uia.click", "visual.click_text",
		"autonomy.click_element", "browser.click_selector", "browser.type_selector", "popup.interact", "popup.auto_interact"
	};

	public string[] BlockedActions { get; init; } = new string[9] { "approve_uac", "accept_uac", "enter_password", "read_password", "make_payment", "delete_unbacked_files", "run_unknown_shell", "send_external_message", "publish_external" };

	public string[] BlockedWindowTitleContains { get; init; } = new string[7] { "Credential", "Credentials", "Contraseña", "Password", "Windows Security", "Seguridad de Windows", "UAC" };
}
