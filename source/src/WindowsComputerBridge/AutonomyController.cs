using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace WindowsComputerBridge;

internal static class AutonomyController
{
	private static readonly object Gate = new object();

	private static AutonomousSession? _session;

	private static JsonObject? _lastActionResult;

	public static bool HasActiveSession
	{
		get
		{
			lock (Gate)
			{
				return _session != null && DateTime.UtcNow <= _session.ExpiresUtc;
			}
		}
	}

	public static JsonObject LastActionResultJson()
	{
		lock (Gate)
		{
			return _lastActionResult?.DeepClone().AsObject() ?? new JsonObject { ["status"] = "none" };
		}
	}

	public static JsonObject StartSession(JsonElement args)
	{
		BridgePolicy bridgePolicy = PolicyStore.Load();
		if (!bridgePolicy.AllowAutonomousSessions)
		{
			throw new McpException(-32400, "Autonomous sessions are disabled by policy.");
		}
		string text = GetString(args, "sessionId", $"autoqa_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}");
		int num = Math.Clamp(GetInt(args, "timeBudgetMinutes", bridgePolicy.DefaultAutonomousMinutes), 1, 240);
		int actionBudget = Math.Clamp(GetInt(args, "actionBudget", bridgePolicy.DefaultAutonomousActionBudget), 1, 5000);
		string text2 = GetString(args, "evidenceDir", Path.Combine(RuntimePaths.Root, "evidence", text));
		Directory.CreateDirectory(text2);
		AutonomousSession autonomousSession = new AutonomousSession
		{
			SessionId = text,
			StartedUtc = DateTime.UtcNow,
			ExpiresUtc = DateTime.UtcNow.AddMinutes(num),
			ActionBudget = actionBudget,
			EvidenceDir = text2,
			EvidenceRequired = GetBool(args, "evidenceRequired", fallback: true),
			ScreenshotBeforeAfter = GetBool(args, "screenshotBeforeAfter", fallback: true),
			AllowedProcesses = GetStringArray(args, "allowedProcesses", new string[1] { "*" }),
			AllowedTitleContains = GetStringArray(args, "allowedTitleContains", Array.Empty<string>()),
			AllowedActions = GetStringArray(args, "allowedActions", new string[15]
			{
				"click", "type_text", "hotkey", "scroll", "computer.click", "computer.type", "computer.hotkey", "computer.scroll", "uia.click", "visual.click_text",
				"autonomy.click_element", "browser.click_selector", "browser.type_selector", "popup.interact", "popup.auto_interact"
			}),
			BlockedActions = GetStringArray(args, "blockedActions", new string[9] { "approve_uac", "accept_uac", "enter_password", "read_password", "make_payment", "delete_unbacked_files", "run_unknown_shell", "send_external_message", "publish_external" }),
			BlockedWindowTitleContains = GetStringArray(args, "blockedWindowTitleContains", bridgePolicy.BlockedWindowTitleContains.Concat(new[] { "UAC" }).Distinct<string>(StringComparer.OrdinalIgnoreCase).ToArray())
		};
		lock (Gate)
		{
			_session = autonomousSession;
			_lastActionResult = new JsonObject
			{
				["status"] = "autonomous_session_started",
				["sessionId"] = autonomousSession.SessionId,
				["timestamp_utc"] = DateTime.UtcNow.ToString("o")
			};
		}
		JsonObject jsonObject = Status("autonomous_session_started");
		AuditLog.Write("autonomy.start_session", jsonObject);
		return jsonObject;
	}

	public static JsonObject StopSession()
	{
		AutonomousSession session;
		lock (Gate)
		{
			session = _session;
			_session = null;
			_lastActionResult = new JsonObject
			{
				["status"] = "autonomous_session_stopped",
				["sessionId"] = session?.SessionId,
				["timestamp_utc"] = DateTime.UtcNow.ToString("o")
			};
		}
		JsonObject jsonObject = new JsonObject
		{
			["status"] = ((session == null) ? "no_autonomous_session" : "autonomous_session_stopped"),
			["session"] = ((session == null) ? null : SessionJson(session))
		};
		AuditLog.Write("autonomy.stop_session", jsonObject);
		return jsonObject;
	}

	public static JsonObject Status(string status = "autonomy_status")
	{
		lock (Gate)
		{
			bool flag = _session != null && DateTime.UtcNow <= _session.ExpiresUtc;
			return new JsonObject
			{
				["status"] = status,
				["active"] = flag,
				["no_human_confirmation_within_scope"] = flag,
				["session"] = ((_session == null) ? null : SessionJson(_session)),
				["last_action_result"] = _lastActionResult?.DeepClone()
			};
		}
	}

	public static void RequireActiveSession()
	{
		lock (Gate)
		{
			if (_session == null || DateTime.UtcNow > _session.ExpiresUtc)
			{
				throw new McpException(-32430, "This autonomous action requires an active autonomous session.");
			}
		}
	}

	public static void AuthorizeInput(string action, ActiveWindowInfo? active)
	{
		lock (Gate)
		{
			if (_session == null)
			{
				return;
			}
			if (DateTime.UtcNow > _session.ExpiresUtc)
			{
				throw new McpException(-32401, "Autonomous session expired.");
			}
			if (ActionMatches(_session.BlockedActions, action))
			{
				throw new McpException(-32402, "Action '" + action + "' is blocked by autonomous policy.");
			}
			if (!ActionMatches(_session.AllowedActions, action))
			{
				throw new McpException(-32403, "Action '" + action + "' is not in autonomous allowedActions.");
			}
			if ((object)active != null)
			{
				string[] blockedWindowTitleContains = _session.BlockedWindowTitleContains;
				foreach (string text in blockedWindowTitleContains)
				{
					if (!string.IsNullOrWhiteSpace(text) && active.Title.Contains(text, StringComparison.OrdinalIgnoreCase))
					{
						throw new McpException(-32404, "Active window title is blocked by autonomous policy: " + text);
					}
				}
				if (!AllowsProcess(_session, active.ProcessName) || !AllowsTitle(_session, active.Title))
				{
					throw new McpException(-32405, "Active window is outside autonomous scope: process=" + active.ProcessName + ", title=" + active.Title);
				}
			}
			if (_session.ActionsUsed >= _session.ActionBudget)
			{
				throw new McpException(-32406, "Autonomous action budget exhausted.");
			}
			_session.ActionsUsed++;
			_lastActionResult = new JsonObject
			{
				["status"] = "authorized",
				["action"] = action,
				["sessionId"] = _session.SessionId,
				["actionsUsed"] = _session.ActionsUsed,
				["actionBudget"] = _session.ActionBudget,
				["timestamp_utc"] = DateTime.UtcNow.ToString("o")
			};
		}
	}

	public static async Task<JsonObject> PreflightActionAsync(JsonElement args)
	{
		string text = GetString(args, "action", "click_element").ToLowerInvariant();
		JsonObject jsonObject = ((!(text == "click_element") && !(text == "click")) ? new JsonObject
		{
			["status"] = "preflight_failed",
			["pass"] = false,
			["reason"] = "Unsupported autonomous preflight action: " + text
		} : (await BuildClickElementPreflightAsync(args, throwOnFail: false)));
		JsonObject jsonObject2 = jsonObject;
		AuditLog.Write("autonomy.preflight_action", jsonObject2);
		return jsonObject2;
	}

	public static async Task<JsonObject> ClickElementAsync(JsonElement args)
	{
		bool execute = GetBool(args, "execute", fallback: true);
		if (execute)
		{
			await PopupInteractionEngine.AutoInteractBeforeActionAsync(args, "autonomy.click_element");
		}
		JsonObject jsonObject = await BuildClickElementPreflightAsync(args, throwOnFail: true);
		if (!execute)
		{
			jsonObject["status"] = "preflight_only";
			return jsonObject;
		}
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		AuthorizeInput("autonomy.click_element", activeWindow);
		JsonObject jsonObject2 = jsonObject["target"].AsObject();
		NativeMethods.Rect absoluteTarget = ReadBbox(jsonObject2);
		int num = absoluteTarget.Left + absoluteTarget.Width / 2;
		int num2 = absoluteTarget.Top + absoluteTarget.Height / 2;
		string text = GetString(args, "button", "left");
		int num3 = Math.Clamp(GetInt(args, "clicks", 1), 1, 3);
		int num4 = Math.Clamp(GetInt(args, "waitAfterMs", 250), 0, 5000);
		bool num5 = GetBool(args, "preferInvokePattern", fallback: true);
		ScreenCaptureResult screenCaptureResult = null;
		ScreenCaptureResult screenCaptureResult2 = null;
		string text2 = null;
		string text3 = null;
		AutonomousSession autonomousSession = CurrentSessionOrThrow();
		if (autonomousSession.ScreenshotBeforeAfter)
		{
			screenCaptureResult = ScreenCapture.Capture(activeWindow);
			(text2, text3) = CreateOverlay(screenCaptureResult, absoluteTarget, "target");
		}
		JsonObject jsonObject3 = new JsonObject
		{
			["attempted"] = false,
			["status"] = "not_requested"
		};
		string text4 = "sendinput_absolute";
		string text5 = jsonObject2["automation_id"]?.GetValue<string>() ?? "";
		string text6 = jsonObject2["type"]?.GetValue<string>() ?? "";
		JsonObject jsonObject4;
		if (num5 && !string.IsNullOrWhiteSpace(text5))
		{
			text4 = "uia_invoke_pattern";
			jsonObject3 = BridgeTools.UiInvokeControl(new JsonObject
			{
				["automationId"] = text5,
				["controlType"] = text6,
				["hwnd"] = ((IntPtr)activeWindow?.Handle).ToInt64().ToString() ?? ""
			}.Deserialize<JsonElement>());
			jsonObject4 = new JsonObject
			{
				["backend"] = text4,
				["invokeResult"] = jsonObject3.DeepClone()
			};
			string text7 = jsonObject3["status"]?.GetValue<string>() ?? "";
			if (!text7.Equals("invoked", StringComparison.OrdinalIgnoreCase) && !text7.Equals("expanded", StringComparison.OrdinalIgnoreCase))
			{
				text4 = "sendinput_absolute_fallback";
				jsonObject4 = InputController.Click(num, num2, text, num3);
			}
		}
		else
		{
			jsonObject4 = InputController.Click(num, num2, text, num3);
		}
		if (num4 > 0)
		{
			Thread.Sleep(num4);
		}
		if (autonomousSession.ScreenshotBeforeAfter)
		{
			screenCaptureResult2 = ScreenCapture.Capture(DesktopState.GetActiveWindow());
		}
		JsonObject jsonObject5 = new JsonObject
		{
			["status"] = "autonomous_element_clicked",
			["session"] = SessionJson(autonomousSession),
			["preflight"] = jsonObject.DeepClone(),
			["center"] = new JsonObject
			{
				["x"] = num,
				["y"] = num2
			},
			["button"] = text,
			["clicks"] = num3,
			["actionBackend"] = text4,
			["invokeResult"] = jsonObject3.DeepClone(),
			["clickDetail"] = jsonObject4.DeepClone(),
			["evidence"] = new JsonObject
			{
				["beforeScreenshot"] = screenCaptureResult?.Path,
				["beforeSha256"] = screenCaptureResult?.Sha256,
				["targetOverlay"] = text2,
				["targetOverlaySha256"] = text3,
				["afterScreenshot"] = screenCaptureResult2?.Path,
				["afterSha256"] = screenCaptureResult2?.Sha256
			},
			["timestamp_utc"] = DateTime.UtcNow.ToString("o")
		};
		RegisterActionResult(jsonObject5);
		AuditLog.Write("autonomy.click_element", jsonObject5);
		return jsonObject5;
	}

	public static async Task<JsonObject> VisualQaScanAsync(JsonElement args)
	{
		int maxDepth = Math.Clamp(GetInt(args, "maxDepth", 5), 1, 10);
		int maxElements = Math.Clamp(GetInt(args, "maxElements", 500), 10, 2000);
		ActiveWindowInfo active = DesktopState.GetActiveWindow();
		ScreenCaptureResult capture = ScreenCapture.Capture(active);
		JsonObject jsonObject = await LocalPerceptionEngine.PerceiveAsync(LocalPerceptionOptions.LiveLoop);
		JsonObject jsonObject2 = VisualInspector.DetectBugs(maxDepth, maxElements, active);
		int num = jsonObject2["issueCount"]?.GetValue<int>() ?? 0;
		JsonObject result = new JsonObject
		{
			["status"] = "visual_qa_scanned",
			["activeWindow"] = DesktopState.ActiveWindowJson(active),
			["screenshot"] = new JsonObject
			{
				["path"] = capture.Path,
				["sha256"] = capture.Sha256,
				["bytes"] = capture.Bytes,
				["bounds"] = capture.BoundsJson.DeepClone()
			},
			["semantic"] = new JsonObject
			{
				["frame_id"] = jsonObject["frame_id"]?.DeepClone(),
				["interactive_count"] = ((jsonObject["interactive_elements"] is JsonArray jsonArray) ? jsonArray.Count : 0),
				["visible_text_count"] = ((jsonObject["visible_text"] is JsonArray jsonArray2) ? jsonArray2.Count : 0),
				["latency_ms"] = jsonObject["latency_ms"]?.DeepClone(),
				["state"] = jsonObject["state"]?.DeepClone()
			},
			["visual_bugs"] = jsonObject2.DeepClone(),
			["issueCount"] = num,
			["requiresAttention"] = num > 0,
			["note"] = "E1 heuristic visual QA. This finds likely layout and UIA geometry defects; pixel-perfect design review still needs screenshot/baseline comparison."
		};
		AuditLog.Write("visual.qa_scan", new
		{
			issueCount = num,
			screenshot = capture.Path
		});
		return result;
	}

	public static void RegisterActionResult(JsonObject result)
	{
		lock (Gate)
		{
			_lastActionResult = result.DeepClone().AsObject();
		}
	}

	private static async Task<JsonObject> BuildClickElementPreflightAsync(JsonElement args, bool throwOnFail)
	{
		double minConfidence = GetDouble(args, "minConfidence", 0.9);
		int stableFrames = Math.Clamp(GetInt(args, "stableFrames", 1), 1, 3);
		JsonObject selected = null;
		JsonObject state = null;
		for (int i = 0; i < stableFrames; i++)
		{
			state = await LocalPerceptionEngine.PerceiveAsync(LocalPerceptionOptions.LiveLoop);
			selected = SelectElement(state, args);
			if (selected == null)
			{
				return Fail("target_not_found", throwOnFail, state, null);
			}
			if (i < stableFrames - 1)
			{
				await Task.Delay(100);
			}
		}
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		if ((object)activeWindow == null)
		{
			return Fail("no_active_window", throwOnFail, state, selected);
		}
		double num = GetDouble(selected, "confidence", 0.0);
		if (num < minConfidence)
		{
			return Fail($"confidence_below_threshold:{num:F2}<{minConfidence:F2}", throwOnFail, state, selected);
		}
		bool flag = GetBool(selected, "visible", fallback: true);
		bool flag2 = GetBool(selected, "enabled", fallback: true);
		if (!flag || !flag2)
		{
			return Fail($"target_not_actionable:visible={flag},enabled={flag2}", throwOnFail, state, selected);
		}
		NativeMethods.Rect inner = ReadBbox(selected);
		if (inner.Width <= 0 || inner.Height <= 0)
		{
			return Fail("target_bbox_invalid", throwOnFail, state, selected);
		}
		if (!RectContainsWithTolerance(activeWindow.Rect, inner, 4))
		{
			return Fail("target_bbox_outside_active_window", throwOnFail, state, selected);
		}
		string value = GetString(args, "processName", "");
		string value2 = GetString(args, "titleContains", "");
		if (!string.IsNullOrWhiteSpace(value) && !activeWindow.ProcessName.Equals(value, StringComparison.OrdinalIgnoreCase))
		{
			return Fail("process_mismatch:" + activeWindow.ProcessName, throwOnFail, state, selected);
		}
		if (!string.IsNullOrWhiteSpace(value2) && !activeWindow.Title.Contains(value2, StringComparison.OrdinalIgnoreCase))
		{
			return Fail("title_mismatch", throwOnFail, state, selected);
		}
		return new JsonObject
		{
			["status"] = "preflight_passed",
			["pass"] = true,
			["activeWindow"] = DesktopState.ActiveWindowJson(activeWindow),
			["target"] = selected.DeepClone(),
			["center"] = new JsonObject
			{
				["x"] = inner.Left + inner.Width / 2,
				["y"] = inner.Top + inner.Height / 2
			},
			["minConfidence"] = minConfidence,
			["stableFrames"] = stableFrames,
			["semanticFrameId"] = state?["frame_id"]?.DeepClone(),
			["timestamp_utc"] = DateTime.UtcNow.ToString("o")
		};
	}

	private static JsonObject Fail(string reason, bool throwOnFail, JsonObject? state, JsonObject? target)
	{
		JsonObject result = new JsonObject
		{
			["status"] = "preflight_failed",
			["pass"] = false,
			["reason"] = reason,
			["semanticFrameId"] = state?["frame_id"]?.DeepClone(),
			["target"] = target?.DeepClone(),
			["timestamp_utc"] = DateTime.UtcNow.ToString("o")
		};
		if (throwOnFail)
		{
			throw new McpException(-32420, "Autonomous preflight failed: " + reason);
		}
		return result;
	}

	private static JsonObject? SelectElement(JsonObject state, JsonElement args)
	{
		if (!(state["interactive_elements"] is JsonArray source))
		{
			return null;
		}
		string id = GetString(args, "id", GetString(args, "elementId", ""));
		string automationId = GetString(args, "automationId", "");
		string text = GetString(args, "text", GetString(args, "textContains", ""));
		string type = GetString(args, "type", "");
		return (from e in source.OfType<JsonObject>()
			where Matches(e, "id", id, exact: true) && Matches(e, "automation_id", automationId, exact: true) && Matches(e, "text", text, exact: false) && Matches(e, "type", type, exact: true)
			orderby GetDouble(e, "confidence", 0.0) descending
			select e).FirstOrDefault();
	}

	private static bool Matches(JsonObject obj, string key, string expected, bool exact)
	{
		if (string.IsNullOrWhiteSpace(expected))
		{
			return true;
		}
		string text = obj[key]?.GetValue<string>() ?? "";
		if (!exact)
		{
			return text.Contains(expected, StringComparison.OrdinalIgnoreCase);
		}
		return text.Equals(expected, StringComparison.OrdinalIgnoreCase);
	}

	private static NativeMethods.Rect ReadBbox(JsonObject element)
	{
		if (!(element["bbox"] is JsonArray { Count: >=4 } jsonArray))
		{
			return default(NativeMethods.Rect);
		}
		int num = ToInt(jsonArray[0]);
		int num2 = ToInt(jsonArray[1]);
		int num3 = ToInt(jsonArray[2]);
		int num4 = ToInt(jsonArray[3]);
		return new NativeMethods.Rect
		{
			Left = num,
			Top = num2,
			Right = num + num3,
			Bottom = num2 + num4
		};
	}

	private static bool RectContainsWithTolerance(NativeMethods.Rect outer, NativeMethods.Rect inner, int tolerance)
	{
		if (inner.Left >= outer.Left - tolerance && inner.Top >= outer.Top - tolerance && inner.Right <= outer.Right + tolerance)
		{
			return inner.Bottom <= outer.Bottom + tolerance;
		}
		return false;
	}

	private static (string Path, string Sha256) CreateOverlay(ScreenCaptureResult capture, NativeMethods.Rect absoluteTarget, string label)
	{
		JsonObject boundsJson = capture.BoundsJson;
		int num = boundsJson["left"]?.GetValue<int>() ?? 0;
		int num2 = boundsJson["top"]?.GetValue<int>() ?? 0;
		using Bitmap bitmap = new Bitmap(capture.Path);
		using Graphics graphics = Graphics.FromImage(bitmap);
		using Pen pen = new Pen(Color.FromArgb(255, 0, 180, 255), 4f);
		using SolidBrush brush = new SolidBrush(Color.FromArgb(180, 0, 0, 0));
		using Font font = new Font("Segoe UI", 12f, FontStyle.Bold);
		Rectangle rect = new Rectangle(absoluteTarget.Left - num, absoluteTarget.Top - num2, absoluteTarget.Width, absoluteTarget.Height);
		graphics.DrawRectangle(pen, rect);
		graphics.FillRectangle(brush, rect.Left, Math.Max(0, rect.Top - 26), 180, 24);
		graphics.DrawString(label, font, Brushes.White, rect.Left + 6, Math.Max(0, rect.Top - 24));
		string text = Path.Combine(Path.GetDirectoryName(capture.Path) ?? RuntimePaths.ScreenshotDir, $"target_overlay_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}.png");
		bitmap.Save(text, ImageFormat.Png);
		using FileStream source = File.OpenRead(text);
		return (Path: text, Sha256: Convert.ToHexString(SHA256.HashData(source)));
	}

	private static AutonomousSession CurrentSessionOrThrow()
	{
		lock (Gate)
		{
			return _session ?? throw new McpException(-32421, "No active autonomous session.");
		}
	}

	private static JsonObject SessionJson(AutonomousSession session)
	{
		return new JsonObject
		{
			["sessionId"] = session.SessionId,
			["startedUtc"] = session.StartedUtc.ToString("o"),
			["expiresUtc"] = session.ExpiresUtc.ToString("o"),
			["actionBudget"] = session.ActionBudget,
			["actionsUsed"] = session.ActionsUsed,
			["actionsRemaining"] = Math.Max(0, session.ActionBudget - session.ActionsUsed),
			["evidenceDir"] = session.EvidenceDir,
			["allowedProcesses"] = StringArrayJson(session.AllowedProcesses),
			["allowedActions"] = StringArrayJson(session.AllowedActions),
			["blockedActions"] = StringArrayJson(session.BlockedActions)
		};
	}

	private static JsonArray StringArrayJson(string[] values)
	{
		JsonArray jsonArray = new JsonArray();
		foreach (string value in values)
		{
			jsonArray.Add(value);
		}
		return jsonArray;
	}

	private static bool ActionMatches(string[] patterns, string action)
	{
		return patterns.Any((string p) => p == "*" || action.Equals(p, StringComparison.OrdinalIgnoreCase) || action.Contains(p, StringComparison.OrdinalIgnoreCase));
	}

	private static bool AllowsProcess(AutonomousSession session, string processName)
	{
		return session.AllowedProcesses.Any((string p) => p == "*" || processName.Equals(p, StringComparison.OrdinalIgnoreCase));
	}

	private static bool AllowsTitle(AutonomousSession session, string title)
	{
		if (session.AllowedTitleContains.Length != 0)
		{
			return session.AllowedTitleContains.Any((string t) => !string.IsNullOrWhiteSpace(t) && title.Contains(t, StringComparison.OrdinalIgnoreCase));
		}
		return true;
	}

	private static string GetString(JsonElement args, string name, string fallback)
	{
		if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
		{
			return fallback;
		}
		return value.GetString() ?? fallback;
	}

	private static int GetInt(JsonElement args, string name, int fallback)
	{
		if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var value2))
		{
			return fallback;
		}
		return value2;
	}

	private static double GetDouble(JsonElement args, string name, double fallback)
	{
		if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var value2))
		{
			return fallback;
		}
		return value2;
	}

	private static double GetDouble(JsonObject obj, string name, double fallback)
	{
		if (!(obj[name] is JsonValue jsonValue) || !jsonValue.TryGetValue<double>(out var value))
		{
			return fallback;
		}
		return value;
	}

	private static bool GetBool(JsonElement args, string name, bool fallback)
	{
		if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || (value.ValueKind != JsonValueKind.True && value.ValueKind != JsonValueKind.False))
		{
			return fallback;
		}
		return value.GetBoolean();
	}

	private static bool GetBool(JsonObject obj, string name, bool fallback)
	{
		if (!(obj[name] is JsonValue jsonValue) || !jsonValue.TryGetValue<bool>(out var value))
		{
			return fallback;
		}
		return value;
	}

	private static string[] GetStringArray(JsonElement args, string name, string[] fallback)
	{
		if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
		{
			return fallback;
		}
		List<string> list = new List<string>();
		foreach (JsonElement item in value.EnumerateArray())
		{
			if (item.ValueKind == JsonValueKind.String)
			{
				string text = item.GetString();
				if (!string.IsNullOrWhiteSpace(text))
				{
					list.Add(text);
				}
			}
		}
		if (list.Count != 0)
		{
			return list.ToArray();
		}
		return fallback;
	}

	private static int ToInt(JsonNode? node)
	{
		if (!(node is JsonValue jsonValue))
		{
			return 0;
		}
		if (jsonValue.TryGetValue<int>(out var value))
		{
			return value;
		}
		if (jsonValue.TryGetValue<double>(out var value2))
		{
			return (int)Math.Round(value2);
		}
		return 0;
	}
}
