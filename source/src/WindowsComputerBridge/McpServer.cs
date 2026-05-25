using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace WindowsComputerBridge;

internal static class McpServer
{
	public static async Task RunAsync()
	{
		while (true)
		{
			string text = await Console.In.ReadLineAsync();
			if (text == null)
			{
				break;
			}
			if (string.IsNullOrWhiteSpace(text))
			{
				continue;
			}
			JsonDocument doc = null;
			try
			{
				try
				{
					doc = JsonDocument.Parse(text);
					JsonElement rootElement = doc.RootElement;
					JsonElement value;
					string text2 = (rootElement.TryGetProperty("method", out value) ? value.GetString() : null);
					if (text2 == null)
					{
						await WriteErrorAsync(rootElement, -32600, "Missing JSON-RPC method.");
						goto end_IL_00c6;
					}
					if (text2.StartsWith("notifications/", StringComparison.Ordinal))
					{
						goto end_IL_00c6;
					}
					JsonElement value2;
					JsonElement id = (rootElement.TryGetProperty("id", out value2) ? value2.Clone() : default(JsonElement));
					await WriteResultAsync(id, text2 switch
					{
						"initialize" => InitializeResult(rootElement), 
						"ping" => new JsonObject(), 
						"tools/list" => ToolsListResult(), 
						"tools/call" => await ToolsCallAsync(rootElement), 
						_ => throw new McpException(-32601, "Unsupported method: " + text2), 
					});
					goto end_IL_00aa;
					end_IL_00c6:;
				}
				catch (McpException ex)
				{
					if (doc == null)
					{
						await WriteRawErrorAsync(-32700, ex.Message);
					}
					else
					{
						await WriteErrorAsync(doc.RootElement, ex.Code, ex.Message);
					}
					goto end_IL_00aa;
				}
				catch (Exception ex2)
				{
					AuditLog.Write("mcp_error", new
					{
						error = ex2.ToString()
					});
					if (doc == null)
					{
						await WriteRawErrorAsync(-32700, ex2.Message);
					}
					else
					{
						await WriteErrorAsync(doc.RootElement, -32603, ex2.Message);
					}
					goto end_IL_00aa;
				}
				end_IL_00aa:;
			}
			finally
			{
				doc?.Dispose();
			}
		}
	}

	private static object InitializeResult(JsonElement request)
	{
		string text = "2024-11-05";
		if (request.TryGetProperty("params", out var value) && value.TryGetProperty("protocolVersion", out var value2) && value2.ValueKind == JsonValueKind.String)
		{
			text = value2.GetString() ?? text;
		}
		return new
		{
			protocolVersion = text,
			capabilities = new
			{
				tools = new { }
			},
			serverInfo = new
			{
				name = "windows-computer-bridge",
				version = BridgeInfo.Version
			}
		};
	}

	private static object ToolsListResult()
	{
		return new
		{
			tools = new object[100]
			{
				Tool("computer.click_tag", "Clicks a visual tag index identified in the last visual.observe(som=true) call.", RequiredSchema(new string[1] { "index" }, ("index", "number", "The tag number to click."))),
				Tool("desktop.show_desktop", "Shows the desktop by minimizing all windows using Win+D.", Schema(("waitMs", "number", "Delay after action."))),
				Tool("desktop.get_foreground_window", "Returns the current foreground window metadata.", new JsonObject()),
				Tool("window.verify_foreground", "Verifies if a specific window is currently in the foreground.", Schema(("hwnd", "string", "Optional handle."), ("processName", "string", "Optional process name."), ("titleContains", "string", "Optional title substring."))),
				Tool("window.wait_for_window", "Waits until a window matching criteria appears.", Schema(("processName", "string", "Process name."), ("titleContains", "string", "Title substring."), ("waitMs", "number", "Timeout."))),
				Tool("ui.find_control", "Finds a UI Automation control and returns its metadata.", Schema(("name", "string", "Name."), ("automationId", "string", "AutomationId."), ("controlType", "string", "ControlType."), ("hwnd", "string", "Window handle."))),
				Tool("ui.invoke_control", "Invokes a UI Automation element (like a button click) via patterns.", Schema(("name", "string", "Name."), ("automationId", "string", "AutomationId."), ("controlType", "string", "ControlType."), ("hwnd", "string", "Window handle."))),
				Tool("ui.open_menu", "Attempts to open a menu by name.", RequiredSchema(new string[1] { "menuName" }, ("menuName", "string", "Menu name."), ("hwnd", "string", "Window handle."))),
				Tool("ui.click_menu_item", "Clicks a menu item by name.", RequiredSchema(new string[1] { "itemName" }, ("itemName", "string", "Item name."), ("hwnd", "string", "Window handle."))),
				Tool("dialog.find_open_dialog", "Detects if an 'Open' file dialog is active.", Schema(("processName", "string", "Parent process name."))),
				Tool("dialog.find_save_dialog", "Detects if a 'Save As' file dialog is active.", Schema(("processName", "string", "Parent process name."))),
				Tool("dialog.set_file_path", "Sets the file path in an active Open/Save dialog.", RequiredSchema(new string[1] { "path" }, ("path", "string", "File path to set."))),
				Tool("dialog.confirm", "Clicks the 'Open' or 'Save' button in a dialog.", new JsonObject()),
				Tool("explorer.open_folder", "Opens a folder in Windows Explorer.", RequiredSchema(new string[1] { "path" }, ("path", "string", "Folder path."))),
				Tool("explorer.create_folder", "Creates a new folder at the specified path.", RequiredSchema(new string[1] { "path" }, ("path", "string", "Folder path."))),
				Tool("explorer.verify_file_exists", "Verifies if a file exists on disk.", RequiredSchema(new string[1] { "path" }, ("path", "string", "File path."))),
				Tool("bridge_status", "Returns bridge version, paths, active window metadata, policy mode, and audit log location.", new JsonObject()),
				Tool("observe", "Captures the current Windows desktop or active window state. Returns active window, cursor, screenshot path, and optionally inline PNG image content.", Schema(("includeImage", "boolean", "Include an inline PNG image in the MCP response."), ("activeWindowOnly", "boolean", "Capture only the active window when possible."))),
				Tool("get_accessibility_tree", "Reads the Microsoft UI Automation tree for the active window with names, control types, automation ids, class names, and bounding rectangles.", Schema(("maxDepth", "number", "Maximum UIA tree depth."), ("maxElements", "number", "Maximum UIA elements returned."))),
				Tool("get_windows", "Lists visible foreground-capable windows with process names, titles, process ids, handles, and rectangles.", Schema(("titleContains", "string", "Optional case-insensitive title filter."), ("processName", "string", "Optional process-name filter without .exe."))),
				Tool("window.list", "Lists foreground-capable windows with hwnd, process, title, bounds, minimized, and foreground state.", Schema(("titleContains", "string", "Optional case-insensitive title filter."), ("processName", "string", "Optional process-name filter without .exe."))),
				Tool("window.find", "Finds a window by hwnd, process name, and/or title substring.", Schema(("hwnd", "string", "Optional window handle, decimal or hex."), ("titleContains", "string", "Optional case-insensitive title filter."), ("processName", "string", "Optional process-name filter without .exe."))),
				Tool("window.is_minimized", "Returns whether a window hwnd is minimized.", RequiredSchema(new string[1] { "hwnd" }, ("hwnd", "string", "Window handle, decimal or hex."))),
				Tool("window.restore", "Restores a minimized window by hwnd.", RequiredSchema(new string[1] { "hwnd" }, ("hwnd", "string", "Window handle, decimal or hex."))),
				Tool("window.focus", "Attempts to make a window the foreground window by hwnd.", RequiredSchema(new string[1] { "hwnd" }, ("hwnd", "string", "Window handle, decimal or hex."))),
				Tool("window.bring_to_front", "Restores, raises, and foregrounds a window by hwnd.", RequiredSchema(new string[1] { "hwnd" }, ("hwnd", "string", "Window handle, decimal or hex."))),
				Tool("window.maximize", "Maximizes a window by hwnd.", RequiredSchema(new string[1] { "hwnd" }, ("hwnd", "string", "Window handle, decimal or hex."))),
				Tool("window.minimize", "Minimizes a window by hwnd.", RequiredSchema(new string[1] { "hwnd" }, ("hwnd", "string", "Window handle, decimal or hex."))),
				Tool("window.close", "Requests a window to close by hwnd using WM_CLOSE.", RequiredSchema(new string[1] { "hwnd" }, ("hwnd", "string", "Window handle, decimal or hex."))),
				Tool("window.ensure_interactive", "Finds, opens when requested, restores, foregrounds, and validates a target window before input or screenshot.", Schema(("hwnd", "string", "Optional window handle, decimal or hex."), ("processName", "string", "Optional process-name filter without .exe."), ("titleContains", "string", "Optional title substring."), ("name", "string", "Optional app name to launch when missing."), ("path", "string", "Optional executable path to launch when missing."), ("arguments", "string", "Optional process arguments."), ("waitMs", "number", "Maximum recovery wait time."))),
				Tool("window.ensure_visible", "Finds, opens when requested, restores, foregrounds, and validates a visible frame for a target window.", Schema(("hwnd", "string", "Optional window handle, decimal or hex."), ("processName", "string", "Optional process-name filter without .exe."), ("titleContains", "string", "Optional title substring."), ("name", "string", "Optional app name to launch when missing."), ("path", "string", "Optional executable path to launch when missing."), ("arguments", "string", "Optional process arguments."), ("waitMs", "number", "Maximum recovery wait time."))),
				Tool("desktop.open_start_menu", "Opens the Windows Start menu with the Windows key.", Schema(("waitMs", "number", "Delay after opening."))),
				Tool("desktop.search_windows", "Opens Start/Search and types a Windows search query.", RequiredSchema(new string[1] { "query" }, ("query", "string", "Search query to type."), ("waitMs", "number", "Delay after typing."))),
				Tool("desktop.open_app", "Opens an app by using Windows Start/Search, with process fallback when needed.", RequiredSchema(new string[1] { "name" }, ("name", "string", "App name or query."), ("processName", "string", "Expected process name."), ("titleContains", "string", "Expected title substring."), ("waitMs", "number", "Window wait time."))),
				Tool("desktop.open_path", "Opens a file or folder path with the Windows shell.", RequiredSchema(new string[1] { "path" }, ("path", "string", "Path to open."), ("waitMs", "number", "Delay after opening."))),
				Tool("desktop.open_url", "Opens a URL with the Windows default browser.", RequiredSchema(new string[1] { "url" }, ("url", "string", "URL to open."), ("waitMs", "number", "Delay after opening."))),
				Tool("computer.open_app", "Opens a Windows app or executable and returns its window when available.", Schema(("name", "string", "App name such as notepad."), ("path", "string", "Executable path."), ("arguments", "string", "Optional process arguments."), ("processName", "string", "Expected process name."), ("titleContains", "string", "Expected title substring."), ("waitMs", "number", "Window wait time."))),
				Tool("computer.observe_active_window", "Ensures the target or active window is interactive, then captures its screenshot.", Schema(("hwnd", "string", "Optional window handle, decimal or hex."), ("processName", "string", "Optional process-name filter without .exe."), ("titleContains", "string", "Optional title substring."), ("includeImage", "boolean", "Include inline PNG."))),
				Tool("desktop.perceive", "Runs the Local Visual Cortex to perceive interactive elements, visible text, and UI bounds without relying on slow remote vision models.", Schema(("includeImage", "boolean", "Include inline base64 image in the result."))),
				Tool("computer.click", "Ensures the target window is interactive, then clicks absolute screen coordinates.", RequiredSchema(new string[2] { "x", "y" }, ("x", "number", "Absolute screen X coordinate."), ("y", "number", "Absolute screen Y coordinate."), ("hwnd", "string", "Optional window handle, decimal or hex."), ("processName", "string", "Optional process-name filter."), ("titleContains", "string", "Optional title substring."), ("button", "string", "left, right, or middle."), ("clicks", "number", "Click count."))),
				Tool("computer.double_click", "Ensures the target window is interactive, then double-clicks absolute screen coordinates.", RequiredSchema(new string[2] { "x", "y" }, ("x", "number", "Absolute screen X coordinate."), ("y", "number", "Absolute screen Y coordinate."), ("hwnd", "string", "Optional window handle, decimal or hex."), ("processName", "string", "Optional process-name filter."), ("titleContains", "string", "Optional title substring."), ("button", "string", "left, right, or middle."))),
				Tool("computer.type", "Ensures the target window is interactive, then types text.", RequiredSchema(new string[1] { "text" }, ("text", "string", "Text to type."), ("hwnd", "string", "Optional window handle, decimal or hex."), ("processName", "string", "Optional process-name filter."), ("titleContains", "string", "Optional title substring."), ("detectHumanInput", "boolean", "Detect physical input during the transaction."), ("charDelayMs", "number", "Delay between typed characters for adversarial tests."))),
				Tool("computer.hotkey", "Ensures the target window is interactive, then sends a keyboard shortcut.", RequiredSchema(new string[1] { "keys" }, ("keys", "string", "Shortcut keys separated by +."), ("hwnd", "string", "Optional window handle, decimal or hex."), ("processName", "string", "Optional process-name filter."), ("titleContains", "string", "Optional title substring."))),
				Tool("computer.press", "Ensures the target window is interactive, then presses one key.", RequiredSchema(new string[1] { "key" }, ("key", "string", "Single key to press, for example enter or esc."), ("hwnd", "string", "Optional window handle, decimal or hex."), ("processName", "string", "Optional process-name filter."), ("titleContains", "string", "Optional title substring."))),
				Tool("computer.scroll", "Ensures the target window is interactive, then sends mouse wheel input.", Schema(("delta", "number", "Wheel steps. Positive scrolls up, negative scrolls down."), ("amount", "number", "Alias for delta."), ("hwnd", "string", "Optional window handle, decimal or hex."), ("processName", "string", "Optional process-name filter."), ("titleContains", "string", "Optional title substring."))),
				Tool("computer.drag", "Ensures the target window is interactive, then drags from one absolute coordinate to another.", RequiredSchema(new string[4] { "x1", "y1", "x2", "y2" }, ("x1", "number", "Start X."), ("y1", "number", "Start Y."), ("x2", "number", "End X."), ("y2", "number", "End Y."), ("hwnd", "string", "Optional window handle, decimal or hex."), ("processName", "string", "Optional process-name filter."), ("titleContains", "string", "Optional title substring."))),
				Tool("computer.action_batch", "Runs window ensure, click, type, hotkey, wait, observe, and open_app actions with recovery before interactive actions.", RequiredSchema(new string[1] { "actions" }, ("actions", "array", "Array of action objects."))),
				Tool("input.begin_transaction", "Creates an audited input transaction marker and snapshots the active window.", Schema(("transactionId", "string", "Optional caller-provided transaction id."))),
				Tool("input.detect_human_interruption", "Samples low-level mouse/keyboard hooks for physical human input over a short duration.", Schema(("durationMs", "number", "Sampling duration in milliseconds."))),
				Tool("input.abort_on_human_input", "Samples for physical human input and reports whether the caller should abort the current action burst.", Schema(("durationMs", "number", "Sampling duration in milliseconds."))),
				Tool("input.recover_focus", "Runs window.ensure_interactive for a target after an interruption.", Schema(("hwnd", "string", "Optional window handle, decimal or hex."), ("processName", "string", "Optional process-name filter without .exe."), ("titleContains", "string", "Optional title substring."), ("name", "string", "Optional app name to launch when missing."), ("path", "string", "Optional executable path to launch when missing."), ("arguments", "string", "Optional process arguments."), ("waitMs", "number", "Maximum recovery wait time."))),
				Tool("input.retry_after_interruption", "Retries one supplied action or action batch after running focus recovery.", Schema(("action", "object", "Single action object to retry."), ("actions", "array", "Action batch to retry."), ("hwnd", "string", "Optional recovery window handle."), ("processName", "string", "Optional recovery process name."), ("titleContains", "string", "Optional recovery title substring."), ("waitMs", "number", "Maximum recovery wait time."))),
				Tool("input.end_transaction", "Creates an audited input transaction end marker.", Schema(("transactionId", "string", "Optional transaction id."), ("status", "string", "Final transaction status."))),
				Tool("autonomy.start_session", "Starts an autonomous QA session: no per-click human confirmation inside allowed scope, with action budget, allowlist/denylist, and evidence.", Schema(("sessionId", "string", "Optional session id."), ("allowedProcesses", "array", "Allowed process names or *."), ("allowedActions", "array", "Allowed action names."), ("blockedActions", "array", "Blocked action names."), ("actionBudget", "number", "Maximum autonomous actions."), ("timeBudgetMinutes", "number", "Maximum session duration."), ("evidenceDir", "string", "Evidence output directory."))),
				Tool("autonomy.stop_session", "Stops the active autonomous QA session.", new JsonObject()),
				Tool("autonomy.status", "Returns autonomous QA session status, remaining action budget, and last action result.", new JsonObject()),
				Tool("autonomy.preflight_action", "Validates a proposed autonomous action against live semantic state without executing it.", Schema(("action", "string", "Action, currently click_element."), ("id", "string", "Semantic element id."), ("automationId", "string", "UIA automation id."), ("text", "string", "Text substring."), ("type", "string", "Element type."), ("processName", "string", "Required process."), ("titleContains", "string", "Required title substring."), ("minConfidence", "number", "Minimum confidence."), ("stableFrames", "number", "Frames to validate."))),
				Tool("autonomy.click_element", "Autonomously clicks a live semantic element after preflight validation and captures before/after evidence.", Schema(("id", "string", "Semantic element id."), ("automationId", "string", "UIA automation id."), ("text", "string", "Text substring."), ("type", "string", "Element type."), ("processName", "string", "Required process."), ("titleContains", "string", "Required title substring."), ("minConfidence", "number", "Minimum confidence."), ("stableFrames", "number", "Frames to validate."), ("execute", "boolean", "False returns preflight only."))),
				Tool("popup.scan", "Scans the whole desktop UIA surface for blocking popups, overlays, browser chrome prompts, and app/system dialogs without acting.", Schema(("processName", "string", "Optional process-name filter without .exe."), ("processId", "number", "Optional process id filter."), ("titleContains", "string", "Optional window title substring."), ("includeNonBlocking", "boolean", "Include non-blocking candidates."), ("includeScreenshot", "boolean", "Capture desktop screenshot evidence."), ("maxDepth", "number", "UIA traversal depth per window."), ("maxElements", "number", "Maximum UIA elements per window."))),
				Tool("popup.interact", "Interacts with one detected popup action under autonomous policy. It classifies risk and blocks dangerous or ambiguous actions.", Schema(("blockerId", "string", "Optional blocker id returned by popup.scan."), ("actionIntent", "string", "Preferred action intent, for example dismiss, acknowledge, deny_permission, allow_permission, continue, cancel."), ("actionLabel", "string", "Optional visible action label to match."), ("allowPermissionActions", "boolean", "Permit contextual permission/continue actions when policy allows them."), ("allowMediumRisk", "boolean", "Permit medium-risk actions."), ("waitAfterMs", "number", "Delay after interaction."), ("verify", "boolean", "Verify blocker was removed or changed."))),
				Tool("popup.auto_interact", "Runs popup.scan then resolves known safe/contextual blockers before the next action. Unknown or dangerous blockers abort with evidence.", Schema(("maxActions", "number", "Maximum popup actions to take."), ("processId", "number", "Optional process id filter."), ("allowPermissionActions", "boolean", "Permit contextual permission/continue actions when policy allows them."), ("allowMediumRisk", "boolean", "Permit medium-risk actions."), ("abortOnUnknown", "boolean", "Abort when an unknown blocking popup is visible."), ("waitAfterMs", "number", "Delay after each interaction."))),
				Tool("visual.observe", "Ensures the target or active window is interactive, then captures a screenshot.", Schema(("hwnd", "string", "Optional window handle, decimal or hex."), ("processName", "string", "Optional process-name filter without .exe."), ("titleContains", "string", "Optional title substring."), ("includeImage", "boolean", "Include inline PNG."))),
				Tool("visual.detect_active_window", "Returns the current foreground window metadata.", new JsonObject()),
				Tool("visual.find_text", "Ensures the target window when specified, then finds visible text with local OCR.", RequiredSchema(new string[1] { "text" }, ("text", "string", "Text to find."), ("activeWindowOnly", "boolean", "Capture active window only."), ("processName", "string", "Optional process-name filter without .exe."), ("titleContains", "string", "Optional case-insensitive window title filter."), ("language", "string", "Tesseract language."))),
				Tool("visual.click_text", "Finds visible text with OCR, then clicks the best matching word or line box.", RequiredSchema(new string[1] { "text" }, ("text", "string", "Text to click."), ("processName", "string", "Optional process-name filter without .exe."), ("titleContains", "string", "Optional case-insensitive window title filter."), ("language", "string", "Tesseract language."))),
				Tool("visual.detect_modal", "Detects likely modal/dialog UI Automation windows in the target or active window.", Schema(("hwnd", "string", "Optional window handle, decimal or hex."), ("processName", "string", "Optional process-name filter without .exe."), ("titleContains", "string", "Optional title substring."), ("maxDepth", "number", "UIA tree depth."), ("maxElements", "number", "Maximum UIA elements."))),
				Tool("uia.click", "Finds a UI Automation element by name/control/automation id and clicks its on-screen bounds with the real mouse.", Schema(("name", "string", "Element name or substring."), ("nameContains", "string", "Element name substring."), ("automationId", "string", "AutomationId to match."), ("controlType", "string", "Control type suffix, for example MenuItem or Button."), ("hwnd", "string", "Optional window handle, decimal or hex."), ("processName", "string", "Optional process-name filter without .exe."), ("titleContains", "string", "Optional title substring."), ("button", "string", "left, right, or middle."), ("clicks", "number", "Click count."), ("waitMs", "number", "Window wait time."))),
				Tool("cdp_start_browser", "Launches Edge or Chrome with a local Chrome DevTools Protocol debugging port.", Schema(("browser", "string", "edge, chrome, or brave."), ("port", "number", "Debugging port."), ("url", "string", "Initial URL."), ("enableNativePrompts", "boolean", "Do not suppress browser prompts; use for real popup gauntlets."), ("forceAccessibility", "boolean", "Force renderer accessibility where supported."), ("extraArgs", "array", "Additional browser command line arguments."))),
				Tool("cdp_list_targets", "Lists CDP browser/page targets from a local debugging port.", Schema(("port", "number", "Debugging port."))),
				Tool("cdp_navigate", "Navigates a CDP page target to a URL.", RequiredSchema(new string[1] { "url" }, ("url", "string", "URL to navigate to."), ("port", "number", "Debugging port."), ("targetId", "string", "Optional target id."))),
				Tool("cdp_eval", "Evaluates JavaScript in a CDP page target and returns the JSON-serializable result.", RequiredSchema(new string[1] { "expression" }, ("expression", "string", "JavaScript expression."), ("port", "number", "Debugging port."), ("targetId", "string", "Optional target id."), ("targetUrlContains", "string", "Optional target URL substring."), ("targetTitleContains", "string", "Optional target title substring."))),
				Tool("cdp_screenshot", "Captures a screenshot from a CDP page target and saves it to the bridge screenshot folder.", Schema(("port", "number", "Debugging port."), ("targetId", "string", "Optional target id."), ("targetUrlContains", "string", "Optional target URL substring."), ("targetTitleContains", "string", "Optional target title substring."), ("fullPage", "boolean", "Capture beyond viewport when supported."))),
				Tool("browser.click_selector", "Autonomously clicks one DOM selector through CDP with before/after screenshot evidence.", RequiredSchema(new string[1] { "selector" }, ("selector", "string", "CSS selector to click."), ("port", "number", "CDP debugging port."), ("targetId", "string", "Optional target id."), ("targetUrlContains", "string", "Optional target URL substring."), ("targetTitleContains", "string", "Optional target title substring."), ("waitAfterMs", "number", "Delay after click."))),
				Tool("browser.type_selector", "Autonomously types into one DOM selector through CDP with before/after screenshot evidence.", RequiredSchema(new string[2] { "selector", "text" }, ("selector", "string", "CSS selector to type into."), ("text", "string", "Text to type."), ("port", "number", "CDP debugging port."), ("targetId", "string", "Optional target id."), ("targetUrlContains", "string", "Optional target URL substring."), ("targetTitleContains", "string", "Optional target title substring."), ("waitAfterMs", "number", "Delay after typing."))),
				Tool("browser.qa_scan", "Captures CDP screenshot and DOM layout summary for autonomous browser visual QA.", Schema(("port", "number", "CDP debugging port."), ("targetId", "string", "Optional target id."), ("targetUrlContains", "string", "Optional target URL substring."), ("targetTitleContains", "string", "Optional target title substring."), ("fullPage", "boolean", "Capture full page."))),
				Tool("ocr_screen", "Runs local Tesseract OCR on the active window or desktop screenshot.", Schema(("activeWindowOnly", "boolean", "Capture active window only."), ("processName", "string", "Optional process-name filter without .exe."), ("titleContains", "string", "Optional case-insensitive window title filter."), ("language", "string", "Tesseract language, for example eng, spa, or eng+spa."), ("includeWords", "boolean", "Return word boxes from TSV output."))),
				Tool("find_text", "Finds visible text with OCR and returns matching word boxes when available.", RequiredSchema(new string[1] { "text" }, ("text", "string", "Text to find."), ("activeWindowOnly", "boolean", "Capture active window only."), ("processName", "string", "Optional process-name filter without .exe."), ("titleContains", "string", "Optional case-insensitive window title filter."), ("language", "string", "Tesseract language."))),
				Tool("visual_capture_baseline", "Captures a named visual baseline image for later local comparison.", RequiredSchema(new string[1] { "name" }, ("name", "string", "Baseline name."), ("activeWindowOnly", "boolean", "Capture active window only."))),
				Tool("visual_compare_to_baseline", "Compares the current screenshot to a named baseline and returns changed regions.", RequiredSchema(new string[1] { "name" }, ("name", "string", "Baseline name."), ("activeWindowOnly", "boolean", "Capture active window only."), ("threshold", "number", "Per-channel difference threshold."))),
				Tool("visual_detect_flicker", "Samples frames over a short duration and reports frame-to-frame visual instability.", Schema(("durationMs", "number", "Sampling duration."), ("samples", "number", "Number of frames."), ("activeWindowOnly", "boolean", "Capture active window only."), ("threshold", "number", "Per-channel difference threshold."))),
				Tool("visual_detect_layout_shift", "Samples UI Automation element bounds over time and reports elements that moved.", Schema(("durationMs", "number", "Sampling duration."), ("maxDepth", "number", "UIA tree depth."), ("maxElements", "number", "Maximum UIA elements."), ("minShiftPx", "number", "Minimum movement in pixels."))),
				Tool("visual_detect_bugs", "Runs heuristic visual/UIA checks for clipping, overflow, offscreen elements, tiny text bounds, and low confidence layout issues.", Schema(("maxDepth", "number", "UIA tree depth."), ("maxElements", "number", "Maximum UIA elements."))),
				Tool("visual.qa_scan", "Runs E1 autonomous visual QA: screenshot evidence, semantic-state summary, and heuristic layout/geometry bug scan.", Schema(("maxDepth", "number", "UIA tree depth."), ("maxElements", "number", "Maximum UIA elements."))),
				Tool("move", "Moves the mouse cursor to absolute screen coordinates.", RequiredSchema(new string[2] { "x", "y" }, ("x", "number", "Absolute screen X coordinate."), ("y", "number", "Absolute screen Y coordinate."))),
				Tool("focus_window", "Brings a window to the foreground by process name and/or title substring before sending OS-level input.", Schema(("processName", "string", "Process name without .exe, for example notepad or msedge."), ("titleContains", "string", "Case-insensitive window title substring."), ("waitMs", "number", "Maximum wait time in milliseconds."))),
				Tool("click", "Performs OS-level mouse click at absolute screen coordinates using Windows input APIs. Audited by default.", RequiredSchema(new string[2] { "x", "y" }, ("x", "number", "Absolute screen X coordinate."), ("y", "number", "Absolute screen Y coordinate."), ("button", "string", "left, right, or middle."), ("clicks", "number", "Number of clicks."), ("approval", "string", "Approval phrase if policy requires it."), ("targetHwnd", "number", "Optional window handle for background invisible click."))),
				Tool("type_text", "Types text into the focused app using Unicode keyboard input. Text content is redacted in logs by default.", RequiredSchema(new string[1] { "text" }, ("text", "string", "Text to type."), ("approval", "string", "Approval phrase if policy requires it."), ("targetHwnd", "number", "Optional window handle for background invisible typing."))),
				Tool("hotkey", "Sends a keyboard shortcut such as ctrl+l, alt+tab, win+r, or ctrl+shift+esc.", RequiredSchema(new string[1] { "keys" }, ("keys", "string", "Shortcut keys separated by +."), ("approval", "string", "Approval phrase if policy requires it."), ("targetHwnd", "number", "Optional window handle for background invisible hotkey."))),
				Tool("scroll", "Sends OS-level mouse wheel input at the current cursor position.", RequiredSchema(new string[1] { "amount" }, ("amount", "number", "Wheel steps. Positive scrolls up, negative scrolls down."), ("approval", "string", "Approval phrase if policy requires it."), ("targetHwnd", "number", "Optional window handle for background invisible scrolling."))),
				Tool("run_action_batch", "Runs a sequence of focus, click, type_text, hotkey, scroll, wait, and observe actions in one MCP call.", RequiredSchema(new string[1] { "actions" }, ("actions", "array", "Array of action objects. Each object requires a type field."))),
				Tool("start_stream", "Starts E0 Live System-Wide Eyes: local MJPEG stream plus /latest-frame, /semantic-state, and /health. Observation only; no actions.", Schema(("port", "number", "Preferred localhost port."), ("fps", "number", "Frames per second, clamped to 1-60."), ("semanticIntervalMs", "number", "Semantic perception loop interval in milliseconds."), ("captureBackend", "string", "auto, copy_from_screen, dxgi_desktop_duplication, or windows_graphics_capture."), ("allowCaptureFallback", "boolean", "Allow fallback to CopyFromScreen when the requested backend fails."))),
				Tool("stop_stream", "Stops the local MJPEG screen stream if running.", new JsonObject()),
				Tool("stream_status", "Returns E0 live stream and semantic perception loop status.", new JsonObject()),
				Tool("capture.backends", "Reports installed/available screen capture backends and their last-known support state.", new JsonObject()),
				Tool("capture.outputs", "Enumerates DXGI adapters/outputs and Windows Forms screens for multi-monitor capture diagnostics.", new JsonObject()),
				Tool("capture.once", "Captures one full-screen PNG using a selected backend and returns path, hash, bytes, bounds, backend, and latency.", Schema(("captureBackend", "string", "auto, copy_from_screen, dxgi_desktop_duplication, or windows_graphics_capture."), ("allowCaptureFallback", "boolean", "Allow fallback to CopyFromScreen when the requested backend fails."), ("includeImage", "boolean", "Include inline base64 PNG only when explicitly requested."))),
				Tool("start_webrtc_stream", "Starts a local WebRTC DataChannel screen stream viewer. Frames are sent over a WebRTC data channel as PNG payloads.", Schema(("port", "number", "Preferred localhost signaling port."), ("fps", "number", "Frames per second, clamped to 1-10."))),
				Tool("stop_webrtc_stream", "Stops the local WebRTC stream server if running.", new JsonObject()),
Tool("engine.run_declarative_flow", "Runs a declarative flow: target -> locate -> act -> optional assert. Returns latency telemetry on success and creates PNG/JSON forensic fixtures on failure. (V 0.0.0.0.29)", RequiredSchema(new string[2] { "action", "locator" }, ("action", "string", "Action to perform: click, double_click, or hover."), ("locator", "object", "Locator semantic payload."), ("target", "object", "Optional target window payload."), ("assert", "object", "Optional post-action assertion payload."))),
				Tool("visual.wait_and_click", "E0 Live stream ultra-fast verification. Waits for text to appear in RAM (via OCR) and clicks it instantly, bypassing disk.", RequiredSchema(new string[2] { "text", "timeoutMs" }, ("text", "string", "Text to wait for and click."), ("timeoutMs", "number", "Max wait time in ms."), ("action", "string", "click (default) or double_click."), ("language", "string", "OCR language, defaults to es (e.g., en, es).")))
			}
		};
	}

	private static object Tool(string name, string description, JsonObject inputSchema)
	{
		return new { name, description, inputSchema };
	}

	private static JsonObject Schema(params (string name, string type, string description)[] props)
	{
		return RequiredSchema(Array.Empty<string>(), props);
	}

	private static JsonObject RequiredSchema(string[] required, params (string name, string type, string description)[] props)
	{
		JsonObject jsonObject = new JsonObject();
		for (int i = 0; i < props.Length; i++)
		{
			(string name, string type, string description) tuple = props[i];
			string item = tuple.name;
			string item2 = tuple.type;
			string item3 = tuple.description;
			jsonObject[item] = new JsonObject
			{
				["type"] = item2,
				["description"] = item3
			};
		}
		JsonObject jsonObject2 = new JsonObject
		{
			["type"] = "object",
			["properties"] = jsonObject,
			["additionalProperties"] = false
		};
		if (required.Length != 0)
		{
			JsonNode[] array = required.Select((string x) => JsonValue.Create(x)).ToArray();
			jsonObject2["required"] = new JsonArray((ReadOnlySpan<JsonNode?>)array);
		}
		return jsonObject2;
	}

	private static async Task<object> ToolsCallAsync(JsonElement request)
	{
		if (!request.TryGetProperty("params", out var value) || !value.TryGetProperty("name", out var value2))
		{
			throw new McpException(-32602, "tools/call requires params.name.");
		}
		string text = value2.GetString() ?? throw new McpException(-32602, "Tool name is empty.");
		JsonElement value3;
		JsonElement args = ((value.TryGetProperty("arguments", out value3) && value3.ValueKind == JsonValueKind.Object) ? value3 : default(JsonElement));
		JsonElement value4;
		return text switch
		{
			"bridge_status" => ToolResult(await BridgeTools.StatusAsync()), 
			"observe" => ToolResult(await BridgeTools.ObserveAsync(args), includeImage: true), 
			"get_accessibility_tree" => ToolResult(await BridgeTools.AccessibilityTreeAsync(args)), 
			"get_windows" => ToolResult(BridgeTools.GetWindows(args)), 
			"window.list" => ToolResult(BridgeTools.WindowList(args)), 
			"window.find" => ToolResult(BridgeTools.WindowFind(args)), 
			"window.is_minimized" => ToolResult(BridgeTools.WindowIsMinimized(args)), 
			"window.restore" => ToolResult(BridgeTools.WindowRestore(args)), 
			"window.focus" => ToolResult(BridgeTools.WindowFocus(args)), 
			"window.bring_to_front" => ToolResult(BridgeTools.WindowBringToFront(args)), 
			"window.maximize" => ToolResult(BridgeTools.WindowMaximize(args)), 
			"window.minimize" => ToolResult(BridgeTools.WindowMinimize(args)), 
			"window.close" => ToolResult(BridgeTools.WindowClose(args)), 
			"window.ensure_interactive" => ToolResult(BridgeTools.WindowEnsureInteractive(args)), 
			"window.ensure_visible" => ToolResult(BridgeTools.WindowEnsureVisible(args)), 
			"window.verify_foreground" => ToolResult(BridgeTools.WindowVerifyForeground(args)), 
			"window.wait_for_window" => ToolResult(await BridgeTools.WindowWaitForWindowAsync(args)), 
			"desktop.show_desktop" => ToolResult(BridgeTools.DesktopShowDesktop(args)), 
			"desktop.get_foreground_window" => ToolResult(BridgeTools.DesktopGetForegroundWindow()), 
			"desktop.open_start_menu" => ToolResult(BridgeTools.DesktopOpenStartMenu(args)), 
			"desktop.search_windows" => ToolResult(BridgeTools.DesktopSearchWindows(args)), 
			"desktop.open_app" => ToolResult(BridgeTools.DesktopOpenApp(args)), 
			"desktop.open_path" => ToolResult(BridgeTools.DesktopOpenPath(args)), 
			"desktop.open_url" => ToolResult(BridgeTools.DesktopOpenUrl(args)), 
			"computer.open_app" => ToolResult(BridgeTools.ComputerOpenApp(args)), 
			"computer.observe_active_window" => ToolResult(BridgeTools.ComputerObserveActiveWindow(args), includeImage: true), 
			"desktop.perceive" => ToolResult(await LocalPerceptionEngine.PerceiveAsync(), args.TryGetProperty("includeImage", out value4) && value4.GetBoolean()), 
			"computer.click" => ToolResult(BridgeTools.ComputerClick(args)), 
			"computer.click_tag" => ToolResult(BridgeTools.ComputerClickTag(args)), 
			"computer.double_click" => ToolResult(BridgeTools.ComputerDoubleClick(args)), 
			"computer.type" => ToolResult(BridgeTools.ComputerType(args)), 
			"computer.hotkey" => ToolResult(BridgeTools.ComputerHotkey(args)), 
			"computer.press" => ToolResult(BridgeTools.ComputerPress(args)), 
			"computer.scroll" => ToolResult(BridgeTools.ComputerScroll(args)), 
			"computer.drag" => ToolResult(BridgeTools.ComputerDrag(args)), 
			"computer.action_batch" => ToolResult(await BridgeTools.ComputerActionBatchAsync(args)), 
			"input.begin_transaction" => ToolResult(BridgeTools.InputBeginTransaction(args)), 
			"input.detect_human_interruption" => ToolResult(BridgeTools.InputDetectHumanInterruption(args)), 
			"input.abort_on_human_input" => ToolResult(BridgeTools.InputAbortOnHumanInput(args)), 
			"input.recover_focus" => ToolResult(BridgeTools.InputRecoverFocus(args)), 
			"input.retry_after_interruption" => ToolResult(await BridgeTools.InputRetryAfterInterruptionAsync(args)), 
			"input.end_transaction" => ToolResult(BridgeTools.InputEndTransaction(args)), 
			"autonomy.start_session" => ToolResult(BridgeTools.AutonomyStartSession(args)), 
			"autonomy.stop_session" => ToolResult(BridgeTools.AutonomyStopSession()), 
			"autonomy.status" => ToolResult(BridgeTools.AutonomyStatus()), 
			"autonomy.preflight_action" => ToolResult(await BridgeTools.AutonomyPreflightActionAsync(args)), 
			"autonomy.click_element" => ToolResult(await BridgeTools.AutonomyClickElementAsync(args)), 
			"popup.scan" => ToolResult(await BridgeTools.PopupScanAsync(args)), 
			"popup.interact" => ToolResult(await BridgeTools.PopupInteractAsync(args)), 
			"popup.auto_interact" => ToolResult(await BridgeTools.PopupAutoInteractAsync(args)), 
			"ui.find_control" => ToolResult(BridgeTools.UiFindControl(args)), 
			"ui.invoke_control" => ToolResult(BridgeTools.UiInvokeControl(args)), 
			"ui.open_menu" => ToolResult(BridgeTools.UiOpenMenu(args)), 
			"ui.click_menu_item" => ToolResult(BridgeTools.UiClickMenuItem(args)), 
			"dialog.find_open_dialog" => ToolResult(BridgeTools.DialogFindOpenDialog(args)), 
			"dialog.find_save_dialog" => ToolResult(BridgeTools.DialogFindSaveDialog(args)), 
			"dialog.set_file_path" => ToolResult(BridgeTools.DialogSetFilePath(args)), 
			"dialog.confirm" => ToolResult(BridgeTools.DialogConfirm()), 
			"explorer.open_folder" => ToolResult(BridgeTools.ExplorerOpenFolder(args)), 
			"explorer.create_folder" => ToolResult(BridgeTools.ExplorerCreateFolder(args)), 
			"explorer.verify_file_exists" => ToolResult(BridgeTools.ExplorerVerifyFileExists(args)), 
			"visual.observe" => ToolResult(BridgeTools.VisualObserve(args), includeImage: true), 
			"visual.detect_active_window" => ToolResult(BridgeTools.VisualDetectActiveWindow()), 
			"visual.find_text" => ToolResult(await BridgeTools.VisualFindTextAsync(args)), 
			"visual.click_text" => ToolResult(await BridgeTools.VisualClickTextAsync(args)), 
			"visual.detect_modal" => ToolResult(BridgeTools.VisualDetectModal(args)), 
			"uia.click" => ToolResult(BridgeTools.UiaClick(args)), 
			"cdp_start_browser" => ToolResult(await BridgeTools.CdpStartBrowserAsync(args)), 
			"cdp_list_targets" => ToolResult(await BridgeTools.CdpListTargetsAsync(args)), 
			"cdp_navigate" => ToolResult(await BridgeTools.CdpNavigateAsync(args)), 
			"cdp_eval" => ToolResult(await BridgeTools.CdpEvalAsync(args)), 
			"cdp_screenshot" => ToolResult(await BridgeTools.CdpScreenshotAsync(args)), 
			"browser.click_selector" => ToolResult(await BridgeTools.BrowserClickSelectorAsync(args)), 
			"browser.type_selector" => ToolResult(await BridgeTools.BrowserTypeSelectorAsync(args)), 
			"browser.qa_scan" => ToolResult(await BridgeTools.BrowserQaScanAsync(args)), 
			"ocr_screen" => ToolResult(await BridgeTools.OcrScreenAsync(args)), 
			"find_text" => ToolResult(await BridgeTools.FindTextAsync(args)), 
			"visual_capture_baseline" => ToolResult(BridgeTools.VisualCaptureBaseline(args)), 
			"visual_compare_to_baseline" => ToolResult(BridgeTools.VisualCompareToBaseline(args)), 
			"visual_detect_flicker" => ToolResult(BridgeTools.VisualDetectFlicker(args)), 
			"visual_detect_layout_shift" => ToolResult(BridgeTools.VisualDetectLayoutShift(args)), 
			"visual_detect_bugs" => ToolResult(BridgeTools.VisualDetectBugs(args)), 
			"visual.qa_scan" => ToolResult(await BridgeTools.VisualQaScanAsync(args)), 
			"move" => ToolResult(BridgeTools.Move(args)), 
			"focus_window" => ToolResult(BridgeTools.FocusWindow(args)), 
			"click" => ToolResult(BridgeTools.Click(args)), 
			"type_text" => ToolResult(BridgeTools.TypeText(args)), 
			"hotkey" => ToolResult(BridgeTools.Hotkey(args)), 
			"scroll" => ToolResult(BridgeTools.Scroll(args)), 
			"run_action_batch" => ToolResult(await BridgeTools.RunActionBatchAsync(args)), 
			"start_stream" => ToolResult(await BridgeTools.StartStreamAsync(args)), 
			"stop_stream" => ToolResult(await BridgeTools.StopStreamAsync()), 
			"stream_status" => ToolResult(BridgeTools.StreamStatus()), 
			"capture.backends" => ToolResult(BridgeTools.CaptureBackends()), 
			"capture.outputs" => ToolResult(BridgeTools.CaptureOutputs()), 
			"capture.once" => ToolResult(BridgeTools.CaptureOnce(args), includeImage: true), 
			"start_webrtc_stream" => ToolResult(await BridgeTools.StartWebRtcStreamAsync(args)), 
			"stop_webrtc_stream" => ToolResult(await BridgeTools.StopWebRtcStreamAsync()), 
			"engine.run_declarative_flow" => ToolResult(await BridgeTools.EngineRunDeclarativeFlowAsync(args)), 
			"visual.wait_and_click" => ToolResult(await BridgeTools.VisualWaitAndClickAsync(args)), 
			_ => throw new McpException(-32601, "Method not found: " + text), 
		};
	}

	private static object ToolResult(JsonObject payload, bool includeImage = false)
	{
		JsonArray jsonArray = new JsonArray
		{
			new JsonObject
			{
				["type"] = "text",
				["text"] = payload.ToJsonString(ProgramJson.IndentedOptions)
			}
		};
		if (includeImage && payload.TryGetPropertyValue("inlineImageBase64", out JsonNode jsonNode) && jsonNode is JsonValue jsonValue && jsonValue.TryGetValue<string>(out string value) && !string.IsNullOrWhiteSpace(value))
		{
			jsonArray.Add(new JsonObject
			{
				["type"] = "image",
				["mimeType"] = "image/png",
				["data"] = value
			});
			payload.Remove("inlineImageBase64");
		}
		return new JsonObject { ["content"] = jsonArray };
	}

	private static async Task WriteResultAsync(JsonElement id, object result)
	{
		JsonObject jsonObject = new JsonObject
		{
			["jsonrpc"] = "2.0",
			["id"] = JsonNode.Parse(id.GetRawText()),
			["result"] = JsonSerializer.SerializeToNode(result, ProgramJson.Options)
		};
		await Console.Out.WriteLineAsync(jsonObject.ToJsonString(ProgramJson.Options));
		await Console.Out.FlushAsync();
	}

	private static async Task WriteErrorAsync(JsonElement request, int code, string message)
	{
		JsonNode value = null;
		if (request.TryGetProperty("id", out var value2))
		{
			value = JsonNode.Parse(value2.GetRawText());
		}
		JsonObject jsonObject = new JsonObject
		{
			["jsonrpc"] = "2.0",
			["id"] = value,
			["error"] = new JsonObject
			{
				["code"] = code,
				["message"] = message
			}
		};
		await Console.Out.WriteLineAsync(jsonObject.ToJsonString(ProgramJson.Options));
		await Console.Out.FlushAsync();
	}

	private static async Task WriteRawErrorAsync(int code, string message)
	{
		JsonObject jsonObject = new JsonObject
		{
			["jsonrpc"] = "2.0",
			["id"] = null,
			["error"] = new JsonObject
			{
				["code"] = code,
				["message"] = message
			}
		};
		await Console.Out.WriteLineAsync(jsonObject.ToJsonString(ProgramJson.Options));
		await Console.Out.FlushAsync();
	}
}
