using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows.Automation;

namespace WindowsComputerBridge;

internal static class PopupClassifier
{
	private static readonly string[] FatalProcessNames = new string[3] { "OfficeC2RClient", "WerFault", "DW20" };

	private static readonly string[] FatalTitleContains = new string[6] { "Se produjo un error", "Error", "Application Error", "Microsoft Office", "Click-to-Run", "Windows Error Reporting" };

	public static PopupClassification AnalyzeForeground(WindowTarget expected)
	{
		ActiveWindowInfo active = DesktopState.GetActiveWindow();
		if ((object)active == null)
		{
			return Empty("no_foreground_window");
		}
		if (IsExpected(active, expected))
		{
			return Empty("foreground_matches_expected", active);
		}
		JsonArray jsonArray = ExtractText(active.Handle, 5, 160);
		string joinedText = string.Join(" ", jsonArray.Select((JsonNode x) => x?.ToString() ?? ""));
		bool flag = FatalProcessNames.Any((string x) => active.ProcessName.Contains(x, StringComparison.OrdinalIgnoreCase));
		bool flag2 = FatalTitleContains.Any((string x) => active.Title.Contains(x, StringComparison.OrdinalIgnoreCase));
		bool flag3 = FatalTitleContains.Any((string x) => joinedText.Contains(x, StringComparison.OrdinalIgnoreCase));
		bool flag4 = active.ClassName.Equals("#32770", StringComparison.OrdinalIgnoreCase) && (flag2 || flag3 || active.ProcessName.Contains("Office", StringComparison.OrdinalIgnoreCase));
		bool flag5 = flag || flag2 || flag3 || flag4;
		JsonObject evidence = new JsonObject
		{
			["activeWindow"] = DesktopState.ActiveWindowJson(active),
			["expected"] = new JsonObject
			{
				["hwnd"] = expected.Handle,
				["processName"] = expected.ProcessName,
				["titleContains"] = expected.TitleContains,
				["name"] = expected.Name
			},
			["fatalByProcess"] = flag,
			["fatalByTitle"] = flag2,
			["fatalByText"] = flag3,
			["fatalByClass"] = flag4,
			["text"] = jsonArray.DeepClone().AsArray()
		};
		return new PopupClassification(IsUnexpected: true, flag5, flag5 ? "fatal_popup_detected" : "unexpected_foreground_window", active, jsonArray, evidence);
	}

	public static JsonObject TerminateAssociatedProcess(PopupClassification classification)
	{
		ActiveWindowInfo window = classification.Window;
		if ((object)window == null)
		{
			return new JsonObject
			{
				["attempted"] = false,
				["reason"] = "no_window"
			};
		}
		JsonObject jsonObject = new JsonObject
		{
			["attempted"] = true,
			["processId"] = window.ProcessId,
			["processName"] = window.ProcessName,
			["hwnd"] = ((IntPtr)window.Handle).ToInt64()
		};
		try
		{
			NativeMethods.PostMessage(window.Handle, 16, IntPtr.Zero, IntPtr.Zero);
			Thread.Sleep(800);
			bool flag = (object)DesktopState.FindWindowByHandle(window.Handle) != null;
			jsonObject["wmClosePosted"] = true;
			jsonObject["stillExistsAfterClose"] = flag;
			if (flag)
			{
				Process.GetProcessById(window.ProcessId).Kill(entireProcessTree: true);
				jsonObject["processKilled"] = true;
			}
			else
			{
				jsonObject["processKilled"] = false;
			}
		}
		catch (Exception ex)
		{
			jsonObject["error"] = ex.Message;
		}
		return jsonObject;
	}

	public static JsonObject ThrowIfFatalForeground(WindowTarget expected, string phase)
	{
		PopupClassification popupClassification = AnalyzeForeground(expected);
		if (!popupClassification.IsFatal)
		{
			return popupClassification.Evidence;
		}
		JsonObject jsonObject = TerminateAssociatedProcess(popupClassification);
		JsonObject payload = new JsonObject
		{
			["status"] = "FAILURE_STATE_popup_detected",
			["phase"] = phase,
			["classification"] = popupClassification.Evidence.DeepClone(),
			["termination"] = jsonObject.DeepClone()
		};
		AuditLog.Write("watchdog.popup_detected", payload);
		throw new McpException(-32035, "FAILURE_STATE_popup_detected during " + phase + ": " + popupClassification.Window?.Title);
	}

	private static PopupClassification Empty(string reason, ActiveWindowInfo? window = null)
	{
		return new PopupClassification(IsUnexpected: false, IsFatal: false, reason, window, new JsonArray(), new JsonObject { ["reason"] = reason });
	}

	private static bool IsExpected(ActiveWindowInfo active, WindowTarget expected)
	{
		if (expected.Handle.HasValue && ((IntPtr)active.Handle).ToInt64() == expected.Handle.Value)
		{
			return true;
		}
		bool num = string.IsNullOrWhiteSpace(expected.ProcessName) || active.ProcessName.Equals(NormalizeProcessName(expected.ProcessName), StringComparison.OrdinalIgnoreCase);
		bool flag = string.IsNullOrWhiteSpace(expected.TitleContains) || active.Title.Contains(expected.TitleContains, StringComparison.OrdinalIgnoreCase);
		return num && flag;
	}

	private static string NormalizeProcessName(string processName)
	{
		if (!processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
		{
			return processName;
		}
		return Path.GetFileNameWithoutExtension(processName);
	}

	private static JsonArray ExtractText(nint hwnd, int maxDepth, int maxElements)
	{
		JsonArray jsonArray = new JsonArray();
		try
		{
			WalkText(AutomationElement.FromHandle(hwnd), 0, maxDepth, maxElements, jsonArray);
		}
		catch (Exception ex)
		{
			jsonArray.Add("[UIA_TEXT_EXTRACTION_ERROR] " + ex.Message);
		}
		return jsonArray;
	}

	private static void WalkText(AutomationElement element, int depth, int maxDepth, int maxElements, JsonArray result)
	{
		if (depth > maxDepth || result.Count >= maxElements)
		{
			return;
		}
		try
		{
			AutomationElement.AutomationElementInformation current = element.Current;
			if (!string.IsNullOrWhiteSpace(current.Name))
			{
				result.Add(current.Name);
			}
		}
		catch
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
			WalkText(item, depth + 1, maxDepth, maxElements, result);
			if (result.Count >= maxElements)
			{
				break;
			}
		}
	}
}
