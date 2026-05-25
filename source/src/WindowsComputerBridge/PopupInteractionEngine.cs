using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Forms;

namespace WindowsComputerBridge;

internal static class PopupInteractionEngine
{
	private sealed class OcrLineSnapshot
	{
		public string Text { get; init; } = "";

		public double Confidence { get; init; }

		public NativeMethods.Rect Bounds { get; init; }

		public List<PopupUiElementSnapshot> Words { get; init; } = new List<PopupUiElementSnapshot>();
	}

	private static readonly string[] BrowserProcessNames = new string[6] { "msedge", "chrome", "firefox", "brave", "opera", "vivaldi" };

	private static readonly string[] LowRiskDismissLabels = new string[32]
	{
		"cerrar", "close", "x", "×", "ok", "aceptar", "entendido", "got it", "done", "dismiss",
		"descartar", "ahora no", "not now", "no gracias", "no thanks", "omitir", "skip", "later", "después", "despues",
		"cancel", "cancelar", "no traducir", "never translate", "don't translate", "do not translate", "not now", "reject optional", "reject all", "solo necesarias",
		"only necessary", "essential only"
	};

	private static readonly string[] LowRiskDenyPermissionLabels = new string[10] { "block", "bloquear", "deny", "denegar", "don't allow", "do not allow", "no permitir", "not allow", "no", "nope" };

	private static readonly string[] PermissionLabels = new string[13]
	{
		"permitir", "allow", "continuar", "continue", "sí", "si", "yes", "aceptar", "accept", "enable",
		"habilitar", "open", "abrir"
	};

	private static readonly string[] DangerTerms = new string[38]
	{
		"password", "contraseña", "contrasena", "contrase", "credential", "credencial", "windows security", "seguridad de windows", "uac", "user account control",
		"control de cuentas", "administrator", "administrador", "payment", "pago", "comprar", "buy", "purchase", "eliminar", "delete",
		"borrar", "format", "formatear", "powershell", "cmd.exe", "terminal", "shell command", "comando shell", "encodedcommand", "save password",
		"guardar contraseña", "install extension", "instalar extensión", "publish", "publicar", "send payment", "transferir", "wallet"
	};

	private static readonly string[] PopupTerms = new string[30]
	{
		"traducir", "translate", "permiso", "permission", "notification", "notificación", "cookies", "cookie", "restore pages", "restaurar páginas",
		"save password", "guardar contraseña", "guardar contrasena", "contrase", "sync", "sincron", "profile", "perfil", "entendido", "got it",
		"ahora no", "not now", "no gracias", "no thanks", "allow", "permitir", "blocked", "bloqueado", "dialog", "modal"
	};

	private static readonly string[] StrongPopupTerms = new string[18]
	{
		"traducir", "translate", "cookies", "cookie", "restore pages", "restaurar páginas", "save password", "guardar contraseña", "guardar contrasena", "contrase",
		"entendido", "got it", "ahora no", "not now", "no gracias", "no thanks", "dialog", "modal"
	};

	private static readonly string[] OcrPopupPhrases = new string[20]
	{
		"wants to show notifications", "quiere mostrar notificaciones", "quiere enviar notificaciones", "show notifications", "mostrar notificaciones", "allow notifications", "permitir notificaciones", "block notifications", "bloquear notificaciones", "deseas traducir",
		"quieres traducir", "translate this page", "traducir esta página", "traducir esta pagina", "save password", "guardar contraseña", "guardar contrasena", "restore pages", "restaurar páginas", "restaurar paginas"
	};

	public static async Task<JsonObject> ScanAsync(JsonElement args)
	{
		List<PopupBlockerSnapshot> list = await ScanInternalWithOcrAsync(args);
		JsonObject result = BuildScanJson(list, GetBool(args, "includeScreenshot", fallback: true));
		AuditLog.Write("popup.scan", new
		{
			blockers = list.Count,
			blocking = list.Count((PopupBlockerSnapshot x) => IsBlocking(x))
		});
		return result;
	}

	public static async Task<JsonObject> InteractAsync(JsonElement args)
	{
		AutonomyController.RequireActiveSession();
		string blockerId = GetString(args, "blockerId", "");
		string actionIntent = GetString(args, "actionIntent", "");
		string actionLabel = GetString(args, "actionLabel", "");
		bool allowPermissionActions = GetBool(args, "allowPermissionActions", fallback: false);
		bool allowMediumRisk = GetBool(args, "allowMediumRisk", fallback: false);
		bool verify = GetBool(args, "verify", fallback: true);
		int waitAfterMs = Math.Clamp(GetInt(args, "waitAfterMs", 350), 0, 5000);
		PopupBlockerSnapshot selected = SelectBlocker(await ScanInternalWithOcrAsync(args), blockerId, includeUnknownBlocking: true) ?? throw new McpException(-32440, "popup.interact found no blocking popup matching the requested blockerId.");
		PopupActionSnapshot action = SelectAction(selected, actionIntent, actionLabel, allowPermissionActions, allowMediumRisk) ?? throw new McpException(-32441, "No policy-allowed popup action for blocker '" + selected.Id + "'.");
		ScreenCaptureResult before = ScreenCapture.Capture(null);
		JsonObject execution = ExecuteAction(selected, action, "popup.interact");
		if (waitAfterMs > 0)
		{
			await Task.Delay(waitAfterMs);
		}
		ScreenCaptureResult after = ScreenCapture.Capture(null);
		List<PopupBlockerSnapshot> list = ((!verify) ? new List<PopupBlockerSnapshot>() : (await ScanInternalWithOcrAsync(args)));
		List<PopupBlockerSnapshot> list2 = list;
		bool flag = verify && list2.Any((PopupBlockerSnapshot x) => SameBlocker(x, selected));
		JsonObject jsonObject = new JsonObject
		{
			["status"] = (flag ? "popup_interaction_verification_failed" : "popup_interacted"),
			["blocker"] = BlockerJson(selected),
			["action"] = ActionJson(action),
			["execution"] = execution.DeepClone(),
			["verifyPopupRemoved"] = verify && !flag,
			["evidence"] = new JsonObject
			{
				["beforeScreenshot"] = before.Path,
				["beforeSha256"] = before.Sha256,
				["afterScreenshot"] = after.Path,
				["afterSha256"] = after.Sha256
			},
			["afterBlockerCount"] = list2.Count,
			["timestamp_utc"] = DateTime.UtcNow.ToString("o")
		};
		AutonomyController.RegisterActionResult(jsonObject);
		AuditLog.Write("popup.interact", jsonObject);
		return jsonObject;
	}

	public static async Task<JsonObject> AutoInteractAsync(JsonElement args, string caller)
	{
		AutonomyController.RequireActiveSession();
		int maxActions = Math.Clamp(GetInt(args, "maxActions", 1), 0, 10);
		bool allowPermissionActions = GetBool(args, "allowPermissionActions", fallback: false);
		bool allowMediumRisk = GetBool(args, "allowMediumRisk", fallback: false);
		bool abortOnUnknown = GetBool(args, "abortOnUnknown", fallback: true);
		int waitAfterMs = Math.Clamp(GetInt(args, "waitAfterMs", 250), 0, 5000);
		ScreenCaptureResult before = ScreenCapture.Capture(null);
		JsonArray actions = new JsonArray();
		JsonArray blockersSeen = new JsonArray();
		bool blocked = false;
		string blockedReason = "";
		for (int i = 0; i < maxActions; i++)
		{
			List<PopupBlockerSnapshot> list = await ScanInternalWithOcrAsync(args);
			foreach (PopupBlockerSnapshot item in list.Where(IsBlocking))
			{
				blockersSeen.Add(BlockerJson(item));
			}
			PopupBlockerSnapshot popupBlockerSnapshot = SelectBlocker(list, "", abortOnUnknown);
			if (popupBlockerSnapshot == null)
			{
				break;
			}
			PopupActionSnapshot popupActionSnapshot = SelectAction(popupBlockerSnapshot, "", "", allowPermissionActions, allowMediumRisk);
			if (popupActionSnapshot == null)
			{
				blocked = true;
				blockedReason = "Blocking popup '" + popupBlockerSnapshot.Id + "' has no policy-allowed action.";
				break;
			}
			JsonObject jsonObject = ExecuteAction(popupBlockerSnapshot, popupActionSnapshot, caller);
			actions.Add(new JsonObject
			{
				["blocker"] = BlockerJson(popupBlockerSnapshot),
				["action"] = ActionJson(popupActionSnapshot),
				["execution"] = jsonObject.DeepClone()
			});
			if (waitAfterMs > 0)
			{
				await Task.Delay(waitAfterMs);
			}
		}
		ScreenCaptureResult after = ScreenCapture.Capture(null);
		List<PopupBlockerSnapshot> list2 = (await ScanInternalWithOcrAsync(args)).Where(IsBlocking).ToList();
		if (abortOnUnknown && !blocked)
		{
			PopupBlockerSnapshot popupBlockerSnapshot2 = list2.FirstOrDefault((PopupBlockerSnapshot x) => x.Risk.Equals("unknown", StringComparison.OrdinalIgnoreCase) || x.Actions.Count == 0);
			if (popupBlockerSnapshot2 != null)
			{
				blocked = true;
				blockedReason = "Unknown blocking popup remains: " + popupBlockerSnapshot2.Id + ".";
			}
		}
		JsonObject obj = new JsonObject
		{
			["status"] = (blocked ? "popup_auto_interact_blocked" : "popup_auto_interact_completed"),
			["caller"] = caller,
			["actionsTaken"] = actions.Count,
			["actions"] = actions,
			["blockersSeen"] = blockersSeen,
			["remainingBlockingCount"] = list2.Count
		};
		JsonNode[] array = list2.Select(BlockerJson).ToArray();
		obj["remainingBlockers"] = new JsonArray((ReadOnlySpan<JsonNode?>)array);
		obj["blocked"] = blocked;
		obj["blockedReason"] = blockedReason;
		obj["evidence"] = new JsonObject
		{
			["beforeScreenshot"] = before.Path,
			["beforeSha256"] = before.Sha256,
			["afterScreenshot"] = after.Path,
			["afterSha256"] = after.Sha256
		};
		obj["timestamp_utc"] = DateTime.UtcNow.ToString("o");
		JsonObject jsonObject2 = obj;
		AutonomyController.RegisterActionResult(jsonObject2);
		AuditLog.Write("popup.auto_interact", jsonObject2);
		if (blocked)
		{
			throw new McpException(-32442, blockedReason);
		}
		return jsonObject2;
	}

	public static async Task<JsonObject> AutoInteractBeforeActionAsync(JsonElement args, string caller)
	{
		if (!GetBool(args, "autoInteractPopups", fallback: true))
		{
			return new JsonObject
			{
				["status"] = "popup_auto_interact_skipped",
				["reason"] = "disabled_by_argument",
				["caller"] = caller
			};
		}
		int num = Math.Clamp(GetInt(args, "popupMaxActions", 3), 0, 5);
		if (num <= 0)
		{
			return new JsonObject
			{
				["status"] = "popup_auto_interact_skipped",
				["reason"] = "max_actions_zero",
				["caller"] = caller
			};
		}
		return await AutoInteractAsync(new JsonObject
		{
			["maxActions"] = num,
			["allowPermissionActions"] = GetBool(args, "allowPopupPermissionActions", fallback: false),
			["allowMediumRisk"] = GetBool(args, "allowPopupMediumRisk", fallback: false),
			["abortOnUnknown"] = GetBool(args, "abortOnUnknownPopup", fallback: true),
			["waitAfterMs"] = GetInt(args, "popupWaitAfterMs", 250),
			["includeScreenshot"] = false
		}.Deserialize<JsonElement>(), caller);
	}

	public static JsonObject AutoInteractBeforeActionSync(JsonElement args, string caller)
	{
		return AutoInteractBeforeActionAsync(args, caller).GetAwaiter().GetResult();
	}

	private static async Task<List<PopupBlockerSnapshot>> ScanInternalWithOcrAsync(JsonElement args)
	{
		List<PopupBlockerSnapshot> blockers = ScanInternal(args);
		if (!GetBool(args, "includeOcr", fallback: true))
		{
			return blockers;
		}
		string language = GetString(args, "language", "eng+spa");
		string text = GetString(args, "ocrScope", "active_window");
		bool hasTargetFilter = GetInt(args, "processId", 0) > 0 || !string.IsNullOrWhiteSpace(GetString(args, "processName", "")) || !string.IsNullOrWhiteSpace(GetString(args, "titleContains", ""));
		bool runFullScreen = text.Equals("full_screen", StringComparison.OrdinalIgnoreCase) || text.Equals("both", StringComparison.OrdinalIgnoreCase);
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		if (!text.Equals("full_screen", StringComparison.OrdinalIgnoreCase))
		{
			List<ActiveWindowInfo> list = ResolveOcrTargets(args, activeWindow);
			foreach (ActiveWindowInfo item in list)
			{
				await AddOcrBlockersAsync(args, item, blockers, language, "active_window");
			}
		}
		bool flag = GetBool(args, "allowCrossProcessOcr", fallback: false);
		if ((runFullScreen || (blockers.Count == 0 && GetBool(args, "ocrFullScreenFallback", fallback: false))) && (!hasTargetFilter || flag))
		{
			await AddOcrBlockersAsync(args, null, blockers, language, "full_screen");
		}
		return (from x in blockers
			orderby IsBlocking(x) descending, x.Confidence descending, x.Window.Rect.Top
			select x).ToList();
	}

	private static List<ActiveWindowInfo> ResolveOcrTargets(JsonElement args, ActiveWindowInfo? active)
	{
		string text = NormalizeProcessName(GetString(args, "processName", ""));
		int processId = GetInt(args, "processId", 0);
		string text2 = GetString(args, "titleContains", "");
		if (!string.IsNullOrWhiteSpace(text) || !string.IsNullOrWhiteSpace(text2))
		{
			return (from w in DesktopState.ListTopLevelWindows(text, text2)
				where processId <= 0 || w.ProcessId == processId
				where w.Rect.Width > 20 && w.Rect.Height > 20
				where !IsIgnoredSystemSurface(w)
				select w).Take(6).ToList();
		}
		if (processId > 0)
		{
			return (from w in DesktopState.ListTopLevelWindows("", "")
				where w.ProcessId == processId
				where w.Rect.Width > 20 && w.Rect.Height > 20
				where !IsIgnoredSystemSurface(w)
				select w).Take(6).ToList();
		}
		if ((object)active != null)
		{
			int num = 1;
			List<ActiveWindowInfo> list = new List<ActiveWindowInfo>(num);
			CollectionsMarshal.SetCount(list, num);
			CollectionsMarshal.AsSpan(list)[0] = active;
			return list;
		}
		return new List<ActiveWindowInfo>();
	}

	private static async Task AddOcrBlockersAsync(JsonElement args, ActiveWindowInfo? targetWindow, List<PopupBlockerSnapshot> blockers, string language, string scope)
	{
		_ = 1;
		try
		{
			int psm = Math.Clamp(GetInt(args, "ocrPsm", 11), 3, 13);
			List<PopupBlockerSnapshot> list = BuildOcrBlockers(await OcrEngine.ReadScreenAsync(targetWindow, language, includeWords: true, psm), targetWindow, scope);
			if (list.Count == 0 && psm != 6)
			{
				list = BuildOcrBlockers(await OcrEngine.ReadScreenAsync(targetWindow, language, includeWords: true), targetWindow, scope + ":psm6_fallback");
			}
			foreach (PopupBlockerSnapshot blocker in list)
			{
				if (!blockers.Any((PopupBlockerSnapshot existing) => RectsOverlap(existing.Window.Rect, blocker.Window.Rect, 0.55) && (existing.Text.Contains((blocker.Text.Length > 80) ? blocker.Text.Substring(0, 80) : blocker.Text, StringComparison.OrdinalIgnoreCase) || blocker.Text.Contains((existing.Text.Length > 80) ? existing.Text.Substring(0, 80) : existing.Text, StringComparison.OrdinalIgnoreCase))))
				{
					blockers.Add(blocker);
				}
			}
		}
		catch (Exception ex)
		{
			AuditLog.Write("popup.scan.ocr_failed", new
			{
				scope = scope,
				target = targetWindow?.Title,
				error = ex.Message
			});
		}
	}

	private static List<PopupBlockerSnapshot> ScanInternal(JsonElement args)
	{
		string processName = NormalizeProcessName(GetString(args, "processName", ""));
		int processId = GetInt(args, "processId", 0);
		string titleContains = GetString(args, "titleContains", "");
		bool flag = GetBool(args, "includeNonBlocking", fallback: false);
		int maxDepth = Math.Clamp(GetInt(args, "maxDepth", 5), 1, 9);
		int maxElements = Math.Clamp(GetInt(args, "maxElements", 450), 20, 2500);
		List<ActiveWindowInfo> list = (from w in DesktopState.ListTopLevelWindows(processName, titleContains)
			where processId <= 0 || w.ProcessId == processId
			where w.Rect.Width > 20 && w.Rect.Height > 20
			where !IsIgnoredSystemSurface(w)
			select w).Take(80).ToList();
		List<PopupBlockerSnapshot> list2 = new List<PopupBlockerSnapshot>();
		foreach (ActiveWindowInfo item in list)
		{
			List<PopupUiElementSnapshot> elements = ReadWindowElements(item, maxDepth, maxElements);
			PopupBlockerSnapshot popupBlockerSnapshot = ClassifyWindow(item, elements);
			if (popupBlockerSnapshot != null && (flag || IsBlocking(popupBlockerSnapshot)))
			{
				list2.Add(popupBlockerSnapshot);
			}
		}
		return (from x in list2
			orderby IsBlocking(x) descending, x.Confidence descending, x.Window.Rect.Top
			select x).ToList();
	}

	private static List<PopupBlockerSnapshot> BuildOcrBlockers(JsonObject ocr, ActiveWindowInfo? targetWindow, string scope)
	{
		if (!(ocr["words"] is JsonArray { Count: not 0 } jsonArray))
		{
			return new List<PopupBlockerSnapshot>();
		}
		JsonObject obj = ocr["captureBounds"] as JsonObject;
		int num = JsonInt(obj, "left");
		int num2 = JsonInt(obj, "top");
		List<PopupUiElementSnapshot> list = new List<PopupUiElementSnapshot>();
		int num3 = 0;
		foreach (JsonNode item in jsonArray)
		{
			if (!(item is JsonObject jsonObject) || !(jsonObject["bounds"] is JsonObject obj2))
			{
				continue;
			}
			string text = jsonObject["text"]?.GetValue<string>()?.Trim() ?? "";
			double num4 = JsonDouble(jsonObject, "confidence");
			if (!string.IsNullOrWhiteSpace(text) && !(num4 < 35.0))
			{
				int num5 = num + JsonInt(obj2, "left");
				int num6 = num2 + JsonInt(obj2, "top");
				int num7 = JsonInt(obj2, "width");
				int num8 = JsonInt(obj2, "height");
				if (num7 > 1 && num8 > 1)
				{
					list.Add(new PopupUiElementSnapshot
					{
						ElementId = $"ocr:word:{num3++}",
						Name = text,
						AutomationId = "",
						ControlType = "ocr.word",
						ClassName = "ocr",
						Source = "ocr",
						Confidence = num4 / 100.0,
						IsEnabled = true,
						IsOffscreen = false,
						Depth = 0,
						Bounds = new NativeMethods.Rect
						{
							Left = num5,
							Top = num6,
							Right = num5 + num7,
							Bottom = num6 + num8
						},
						Element = null
					});
				}
			}
		}
		List<OcrLineSnapshot> list2 = GroupOcrLines(list);
		if (list2.Count == 0)
		{
			return new List<PopupBlockerSnapshot>();
		}
		List<OcrLineSnapshot> relevantLines = list2.Where((OcrLineSnapshot line) => HasPopupText(line.Text) || ContainsAny(line.Text, DangerTerms) || IsMeaningfulOcrActionText(line.Text)).ToList();
		if (relevantLines.Count == 0)
		{
			return new List<PopupBlockerSnapshot>();
		}
		List<OcrLineSnapshot> list3 = (from line in list2
			where relevantLines.Any((OcrLineSnapshot seed) => AreLinesNear(seed.Bounds, line.Bounds))
			orderby line.Bounds.Top
			select line).ToList();
		if (list3.Count == 0)
		{
			list3 = relevantLines;
		}
		string text2 = string.Join(" | ", from line in list3
			select line.Text into x
			where !string.IsNullOrWhiteSpace(x)
			select x).Trim();
		if (string.IsNullOrWhiteSpace(text2))
		{
			return new List<PopupBlockerSnapshot>();
		}
		NativeMethods.Rect rect = ExpandRect(UnionRects(list3.Select((OcrLineSnapshot line) => line.Bounds)), 12);
		ActiveWindowInfo active = targetWindow ?? DesktopState.GetActiveWindow() ?? new ActiveWindowInfo("", "", 0, IntPtr.Zero, "OCR", rect);
		int num9 = Math.Max(1, JsonInt(obj, "width"));
		int num10 = Math.Max(1, JsonInt(obj, "height"));
		double num11 = (double)(rect.Width * rect.Height) / (double)(num9 * num10);
		bool flag = list3.Any((OcrLineSnapshot line) => IsMeaningfulOcrActionText(line.Text));
		bool flag2 = ContainsAny(text2, DangerTerms);
		bool flag3 = ContainsAny(text2, OcrPopupPhrases);
		if (!flag2 && !flag && !flag3)
		{
			return new List<PopupBlockerSnapshot>();
		}
		if (num11 > 0.35 && list3.Count > 6 && !flag2 && !HasStrongPopupText(text2))
		{
			return new List<PopupBlockerSnapshot>();
		}
		if (num11 > 0.62 && !flag)
		{
			return new List<PopupBlockerSnapshot>();
		}
		bool isBrowser = BrowserProcessNames.Any((string x) => active.ProcessName.Equals(x, StringComparison.OrdinalIgnoreCase));
		string haystack = $"{active.ProcessName} {active.Title} {text2}".ToLowerInvariant();
		string text3 = DetermineType(haystack, isBrowser, hasDialogClass: false);
		string intent = DetermineIntent(haystack, text3);
		string risk = (flag2 ? "blocked" : DetermineRisk(haystack, intent));
		double confidence = Math.Clamp(0.58 + (HasPopupText(text2) ? 0.18 : 0.0) + (list3.Any((OcrLineSnapshot line) => IsOcrActionText(line.Text)) ? 0.14 : 0.0) + (flag2 ? 0.08 : 0.0), 0.55, 0.96);
		List<PopupUiElementSnapshot> list4 = new List<PopupUiElementSnapshot>();
		list4.AddRange(list3.Select((OcrLineSnapshot line, int i) => new PopupUiElementSnapshot
		{
			ElementId = $"ocr:line:{i}",
			Name = line.Text,
			AutomationId = "",
			ControlType = (IsOcrActionText(line.Text) ? "ocr.button" : "ocr.text"),
			ClassName = "ocr",
			Source = "ocr",
			Confidence = line.Confidence / 100.0,
			IsEnabled = true,
			IsOffscreen = false,
			Depth = 0,
			Bounds = line.Bounds,
			Element = null
		}));
		PopupBlockerSnapshot popupBlockerSnapshot = new PopupBlockerSnapshot
		{
			Id = "ocr:blocker:" + StableToken(scope + text3 + text2 + rect.Left + rect.Top),
			Window = new ActiveWindowInfo("OCR Visual Popup Candidate", active.ProcessName, active.ProcessId, active.Handle, "OCR", rect),
			Type = text3,
			Intent = intent,
			Severity = "blocking",
			Risk = risk,
			Confidence = confidence,
			Reason = $"ocr_popup_candidate; scope={scope}; words={list.Count}; lines={list3.Count}; active_process={active.ProcessName}",
			Text = ((text2.Length <= 1000) ? text2 : text2.Substring(0, 1000)),
			Elements = list4
		};
		popupBlockerSnapshot.Actions.AddRange(BuildActions(popupBlockerSnapshot));
		int num12 = 1;
		List<PopupBlockerSnapshot> list5 = new List<PopupBlockerSnapshot>(num12);
		CollectionsMarshal.SetCount(list5, num12);
		CollectionsMarshal.AsSpan(list5)[0] = popupBlockerSnapshot;
		return list5;
	}

	private static List<OcrLineSnapshot> GroupOcrLines(List<PopupUiElementSnapshot> words)
	{
		List<List<PopupUiElementSnapshot>> list = new List<List<PopupUiElementSnapshot>>();
		foreach (PopupUiElementSnapshot word in from w in words
			orderby w.Bounds.Top, w.Bounds.Left
			select w)
		{
			int centerY = word.Bounds.Top + word.Bounds.Height / 2;
			List<PopupUiElementSnapshot> list2 = list.FirstOrDefault(delegate(List<PopupUiElementSnapshot> existing)
			{
				NativeMethods.Rect rect = UnionRects(existing.Select((PopupUiElementSnapshot item) => item.Bounds));
				return Math.Abs(rect.Top + rect.Height / 2 - centerY) <= Math.Max(8, Math.Min(24, Math.Max(rect.Height, word.Bounds.Height)));
			});
			if (list2 == null)
			{
				int num = 1;
				List<PopupUiElementSnapshot> list3 = new List<PopupUiElementSnapshot>(num);
				CollectionsMarshal.SetCount(list3, num);
				CollectionsMarshal.AsSpan(list3)[0] = word;
				list.Add(list3);
			}
			else
			{
				list2.Add(word);
			}
		}
		return (from line in list.Select(delegate(List<PopupUiElementSnapshot> line)
			{
				List<PopupUiElementSnapshot> list4 = line.OrderBy((PopupUiElementSnapshot w) => w.Bounds.Left).ToList();
				return new OcrLineSnapshot
				{
					Text = string.Join(" ", list4.Select((PopupUiElementSnapshot w) => w.Name)),
					Confidence = list4.Average((PopupUiElementSnapshot w) => w.Confidence * 100.0),
					Bounds = UnionRects(list4.Select((PopupUiElementSnapshot w) => w.Bounds)),
					Words = list4
				};
			})
			where !string.IsNullOrWhiteSpace(line.Text)
			orderby line.Bounds.Top, line.Bounds.Left
			select line).ToList();
	}

	private static PopupBlockerSnapshot? ClassifyWindow(ActiveWindowInfo window, List<PopupUiElementSnapshot> elements)
	{
		List<string> values = (from x in elements.Select((PopupUiElementSnapshot e) => e.Name).Append(window.Title)
			where !string.IsNullOrWhiteSpace(x)
			select x).Distinct<string>(StringComparer.OrdinalIgnoreCase).Take(80).ToList();
		string text = string.Join(" | ", values);
		string text2 = $"{window.ProcessName} {window.Title} {window.ClassName} {text}".ToLowerInvariant();
		string text3 = (window.Title + " " + text).ToLowerInvariant();
		bool flag = BrowserProcessNames.Any((string x) => window.ProcessName.Equals(x, StringComparison.OrdinalIgnoreCase));
		bool flag2 = ContainsAny(text2, PopupTerms);
		bool flag3 = ContainsAny(text3, DangerTerms);
		bool flag4 = window.ClassName.Equals("#32770", StringComparison.OrdinalIgnoreCase) || window.ClassName.Contains("Dialog", StringComparison.OrdinalIgnoreCase) || window.Title.Contains("Dialog", StringComparison.OrdinalIgnoreCase);
		int num = elements.Count((PopupUiElementSnapshot e) => IsActionControl(e));
		int width = window.Rect.Width;
		int num2;
		if (width > 120 && width < 1000)
		{
			width = window.Rect.Height;
			num2 = ((width > 80 && width < 800) ? 1 : 0);
		}
		else
		{
			num2 = 0;
		}
		bool flag5 = (byte)num2 != 0;
		bool flag6 = flag && IsLargeDesktopWindow(window.Rect);
		List<PopupUiElementSnapshot> popupTextElements = (from e in elements
			where HasPopupText(e.Name)
			where HasValidBounds(e.Bounds)
			where !IsBrowserFrameElement(window, e)
			select e).ToList();
		bool flag7 = popupTextElements.Any((PopupUiElementSnapshot e) => e.Bounds.Top <= window.Rect.Top + 360 || e.Bounds.Bottom >= window.Rect.Bottom - 280 || (e.Bounds.Left > window.Rect.Left + window.Rect.Width / 5 && e.Bounds.Right < window.Rect.Right - window.Rect.Width / 5));
		bool flag8 = flag && !flag6 && flag2 && flag7 && num > 0;
		if (flag && flag6 && popupTextElements.Any())
		{
			flag8 = true;
		}
		bool flag9 = flag4 || (!flag && flag2 && num > 0);
		int num3 = elements.Count((PopupUiElementSnapshot e) => IsActionControl(e) && HasValidBounds(e.Bounds));
		if (!flag3 && !flag8 && !flag9 && num3 == 0)
		{
			return null;
		}
		string text4 = DetermineType(text2, flag, flag4);
		string intent = DetermineIntent(text2, text4);
		string severity = ((flag3 || flag8 || flag9 || (flag && flag5 && flag2 && num > 0)) ? "blocking" : "non_blocking");
		string risk = (flag3 ? "blocked" : DetermineRisk(text2, intent));
		double confidence = Math.Clamp((flag2 ? 0.38 : 0.0) + (flag4 ? 0.55 : 0.0) + (flag8 ? 0.22 : 0.0) + ((num > 0) ? 0.14 : 0.0) + (flag5 ? 0.05 : 0.0), 0.35, 0.99);
		string id = $"popup:{NormalizeProcessName(window.ProcessName)}:{((IntPtr)window.Handle).ToInt64():x}:{StableToken(text4 + text)}";
		PopupBlockerSnapshot popupBlockerSnapshot = new PopupBlockerSnapshot
		{
			Id = id,
			Window = window,
			Type = text4,
			Intent = intent,
			Severity = severity,
			Risk = risk,
			Confidence = confidence,
			Reason = BuildReason(flag, flag2, flag4, flag3, num),
			Text = ((text.Length <= 1000) ? text : text.Substring(0, 1000)),
			Elements = ((flag8 && popupTextElements.Count > 0) ? elements.Where((PopupUiElementSnapshot e) => IsNearPopupTextElement(e, popupTextElements) && !IsBrowserFrameElement(window, e)).ToList() : elements)
		};
		popupBlockerSnapshot.Actions.AddRange(BuildActions(popupBlockerSnapshot));
		return popupBlockerSnapshot;
	}

	private static string DetermineType(string haystack, bool isBrowser, bool hasDialogClass)
	{
		if ((haystack.Contains("traducir") || haystack.Contains("translate")) && isBrowser)
		{
			return "browser_translate_prompt";
		}
		if ((haystack.Contains("notification") || haystack.Contains("notificación") || haystack.Contains("permission") || haystack.Contains("permiso")) && isBrowser)
		{
			return "browser_permission_prompt";
		}
		if ((haystack.Contains("sync") || haystack.Contains("sincron") || haystack.Contains("profile") || haystack.Contains("perfil")) && isBrowser)
		{
			return "browser_profile_or_sync_modal";
		}
		if (haystack.Contains("cookie"))
		{
			return "cookie_banner_or_prompt";
		}
		if (haystack.Contains("restore pages") || haystack.Contains("restaurar páginas"))
		{
			return "browser_restore_pages_prompt";
		}
		if (haystack.Contains("save password") || haystack.Contains("guardar contraseña"))
		{
			return "password_save_prompt";
		}
		if (hasDialogClass)
		{
			return "system_or_app_dialog";
		}
		if (!isBrowser)
		{
			return "app_overlay";
		}
		return "browser_chrome_overlay";
	}

	private static string DetermineIntent(string haystack, string type)
	{
		switch (type)
		{
		case "browser_translate_prompt":
			return "translation_choice";
		case "browser_permission_prompt":
			return "permission_request";
		case "password_save_prompt":
			return "credential_storage_request";
		case "cookie_banner_or_prompt":
			return "privacy_consent";
		default:
			if (haystack.Contains("error") || haystack.Contains("fallo"))
			{
				return "error_dialog";
			}
			if (haystack.Contains("entendido") || haystack.Contains("got it"))
			{
				return "acknowledge";
			}
			return "flow_blocker";
		}
	}

	private static string DetermineRisk(string haystack, string intent)
	{
		if ((intent == "permission_request" || intent == "privacy_consent") ? true : false)
		{
			return "medium";
		}
		if ((intent == "credential_storage_request" || intent == "error_dialog") ? true : false)
		{
			return "blocked";
		}
		if (haystack.Contains("allow") || haystack.Contains("permitir") || haystack.Contains("accept") || haystack.Contains("aceptar"))
		{
			return "medium";
		}
		return "low";
	}

	private static IEnumerable<PopupActionSnapshot> BuildActions(PopupBlockerSnapshot blocker)
	{
		List<PopupActionSnapshot> list = new List<PopupActionSnapshot>();
		foreach (PopupUiElementSnapshot item in (from e in blocker.Elements.Where(IsActionControl)
			where HasValidBounds(e.Bounds)
			where !IsBrowserFrameElement(blocker.Window, e)
			group e by $"{NormalizeLabel(e.Name)}|{e.Bounds.Left}|{e.Bounds.Top}" into g
			select g.First()).ToList())
		{
			string text = (string.IsNullOrWhiteSpace(item.Name) ? item.AutomationId : item.Name);
			string text2 = NormalizeLabel(text);
			if (!string.IsNullOrWhiteSpace(text2))
			{
				string text3 = ClassifyActionRisk(blocker, text2);
				string intent = ClassifyActionIntent(blocker, text2, text3);
				list.Add(new PopupActionSnapshot
				{
					Id = "action:" + StableToken(blocker.Id + text2 + item.Bounds.Left + item.Bounds.Top),
					Intent = intent,
					Label = text,
					Risk = text3,
					RequiresTaskContext = (text3 == "medium"),
					Blocked = (text3 == "blocked"),
					Reason = ActionReason(blocker, text2, text3),
					Element = item
				});
			}
		}
		bool num = BrowserProcessNames.Any((string x) => blocker.Window.ProcessName.Equals(x, StringComparison.OrdinalIgnoreCase));
		if (num && blocker.Type == "browser_translate_prompt" && !blocker.Risk.Equals("blocked", StringComparison.OrdinalIgnoreCase) && !list.Any(delegate(PopupActionSnapshot a)
		{
			switch (a.Intent)
			{
			case "browser_popup_close":
			case "dismiss":
			case "deny_translation":
				return true;
			default:
				return false;
			}
		}))
		{
			PopupActionSnapshot popupActionSnapshot = BuildBrowserPopupCloseAction(blocker);
			if (popupActionSnapshot != null)
			{
				list.Add(popupActionSnapshot);
			}
		}
		if (num && !blocker.Risk.Equals("blocked", StringComparison.OrdinalIgnoreCase) && !list.Any(delegate(PopupActionSnapshot a)
		{
			switch (a.Intent)
			{
			case "dismiss":
			case "acknowledge":
			case "deny_permission":
			case "cancel":
			case "deny_translation":
				return true;
			default:
				return false;
			}
		}))
		{
			list.Add(new PopupActionSnapshot
			{
				Id = "action:" + StableToken(blocker.Id + ":escape"),
				Intent = ((blocker.Intent == "permission_request") ? "deny_permission" : "dismiss"),
				Label = "ESCAPE",
				Risk = "low",
				RequiresTaskContext = false,
				Blocked = false,
				Reason = "Browser chrome overlay exposes no reliable UIA button; Escape is a low-risk dismiss/deny action.",
				Element = null
			});
		}
		if (!num && !list.Any(delegate(PopupActionSnapshot a)
		{
			switch (a.Intent)
			{
			case "dismiss":
			case "acknowledge":
			case "deny_permission":
			case "cancel":
				return true;
			default:
				return false;
			}
		}) && blocker.Window.Handle != IntPtr.Zero && !blocker.Risk.Equals("blocked", StringComparison.OrdinalIgnoreCase))
		{
			list.Add(new PopupActionSnapshot
			{
				Id = "action:" + StableToken(blocker.Id + ":wm_close"),
				Intent = "window_close",
				Label = "WM_CLOSE",
				Risk = ((blocker.Risk == "medium") ? "medium" : "low"),
				RequiresTaskContext = (blocker.Risk == "medium"),
				Blocked = false,
				Reason = "No UIA action button was found; WM_CLOSE is available only under popup policy.",
				Element = null
			});
		}
		return list.OrderBy(ActionPriority);
	}

	private static PopupActionSnapshot? BuildBrowserPopupCloseAction(PopupBlockerSnapshot blocker)
	{
		NativeMethods.Rect rect = ResolveBrowserPopupRect(blocker);
		if (!HasValidBounds(rect) || rect.Width < 90 || rect.Height < 70)
		{
			return null;
		}
		PopupUiElementSnapshot popupUiElementSnapshot = FindBrowserPopupCloseCandidate(blocker, rect);
		if (popupUiElementSnapshot != null)
		{
			return new PopupActionSnapshot
			{
				Id = "action:" + StableToken(blocker.Id + ":browser_uia_close_candidate"),
				Intent = "browser_popup_close",
				Label = (string.IsNullOrWhiteSpace(popupUiElementSnapshot.Name) ? "BROWSER_POPUP_CLOSE_CANDIDATE" : popupUiElementSnapshot.Name),
				Risk = "low",
				RequiresTaskContext = false,
				Blocked = false,
				Reason = "Browser translate bubble exposes a compact top-right close candidate inside the popup bounds.",
				Element = popupUiElementSnapshot
			};
		}
		bool num = rect.Height <= 180;
		int num2 = (num ? Math.Clamp((int)Math.Round((double)Math.Min(rect.Width, rect.Height) * 0.14), 28, 34) : Math.Clamp((int)Math.Round((double)Math.Min(rect.Width, rect.Height) * 0.1), 28, 34));
		int num3 = (num ? Math.Clamp((int)Math.Round((double)rect.Width * 0.07), 28, 42) : Math.Clamp((int)Math.Round((double)rect.Width * 0.095), 34, 52));
		int num4 = Math.Clamp((int)Math.Round((double)rect.Height * 0.08), 22, 34);
		int num5 = Math.Max(rect.Left + num2 + 1, rect.Right - num3);
		int num6 = Math.Max(rect.Left + 1, num5 - num2);
		int num7 = Math.Min(rect.Bottom - num2 - 1, rect.Top + num4);
		int num8 = Math.Min(rect.Bottom - 1, num7 + num2);
		if (num5 <= num6 || num8 <= num7)
		{
			return null;
		}
		PopupUiElementSnapshot element = new PopupUiElementSnapshot
		{
			ElementId = "cv:" + StableToken(blocker.Id + ":browser_close_x"),
			Name = "Browser popup close",
			AutomationId = "",
			ControlType = "ControlType.Button",
			ClassName = "SyntheticVisualCloseButton",
			Source = "cv",
			Confidence = 0.72,
			IsEnabled = true,
			IsOffscreen = false,
			Depth = 0,
			Bounds = new NativeMethods.Rect
			{
				Left = num6,
				Top = num7,
				Right = num5,
				Bottom = num8
			},
			Element = null
		};
		return new PopupActionSnapshot
		{
			Id = "action:" + StableToken(blocker.Id + ":browser_close_x"),
			Intent = "browser_popup_close",
			Label = "BROWSER_POPUP_CLOSE_X",
			Risk = "low",
			RequiresTaskContext = false,
			Blocked = false,
			Reason = "Browser translate bubble exposes no reliable UIA close button; click the validated top-right close affordance inside the popup bounds.",
			Element = element
		};
	}

	private static NativeMethods.Rect ResolveBrowserPopupRect(PopupBlockerSnapshot blocker)
	{
		NativeMethods.Rect rect = blocker.Window.Rect;
		return (from e in blocker.Elements.Where((PopupUiElementSnapshot e) => HasValidBounds(e.Bounds)).Where(delegate(PopupUiElementSnapshot e)
			{
				int width = e.Bounds.Width;
				return width >= 160 && width <= 760;
			}).Where(delegate(PopupUiElementSnapshot e)
			{
				int height = e.Bounds.Height;
				return height >= 80 && height <= 460;
			})
			where e.Name.Contains("traducir", StringComparison.OrdinalIgnoreCase) || e.Name.Contains("translate", StringComparison.OrdinalIgnoreCase) || e.ClassName.Contains("BubbleFrameView", StringComparison.OrdinalIgnoreCase) || e.ClassName.Contains("LocationBarBubble", StringComparison.OrdinalIgnoreCase)
			orderby (!e.Name.Contains("traducir", StringComparison.OrdinalIgnoreCase) && !e.Name.Contains("translate", StringComparison.OrdinalIgnoreCase)) ? 1 : 0, e.Bounds.Width * e.Bounds.Height descending
			select e).FirstOrDefault()?.Bounds ?? rect;
	}

	private static PopupUiElementSnapshot? FindBrowserPopupCloseCandidate(PopupBlockerSnapshot blocker, NativeMethods.Rect rect)
	{
		return (from e in (from e in (from e in blocker.Elements
					where HasValidBounds(e.Bounds)
					where RectContains(rect, e.Bounds, 64)
					select e).Where(delegate(PopupUiElementSnapshot e)
				{
					int width = e.Bounds.Width;
					return width >= 16 && width <= 90;
				}).Where(delegate(PopupUiElementSnapshot e)
				{
					int height = e.Bounds.Height;
					return height >= 12 && height <= 60;
				})
				where e.ControlType.Contains("Button", StringComparison.OrdinalIgnoreCase) || e.Name.Contains("cerrar", StringComparison.OrdinalIgnoreCase) || e.Name.Contains("close", StringComparison.OrdinalIgnoreCase)
				select e).Where(delegate(PopupUiElementSnapshot e)
			{
				double num = (double)e.Bounds.Left + (double)e.Bounds.Width / 2.0;
				double num2 = (double)e.Bounds.Top + (double)e.Bounds.Height / 2.0;
				return num >= (double)rect.Left + (double)rect.Width * 0.72 && num2 >= (double)rect.Top + (double)rect.Height * 0.1 && num2 <= (double)rect.Top + (double)rect.Height * 0.38;
			})
			orderby (!e.Name.Contains("cerrar", StringComparison.OrdinalIgnoreCase) && !e.Name.Contains("close", StringComparison.OrdinalIgnoreCase)) ? 1 : 0, Math.Abs((double)e.Bounds.Left + (double)e.Bounds.Width / 2.0 - ((double)rect.Right - (double)rect.Width * 0.08))
			select e).FirstOrDefault();
	}

	private static bool RectContains(NativeMethods.Rect outer, NativeMethods.Rect inner, int tolerance)
	{
		if (inner.Left >= outer.Left - tolerance && inner.Top >= outer.Top - tolerance && inner.Right <= outer.Right + tolerance)
		{
			return inner.Bottom <= outer.Bottom + tolerance;
		}
		return false;
	}

	private static string ClassifyActionRisk(PopupBlockerSnapshot blocker, string label)
	{
		if (DangerTerms.Any((string term) => label.Contains(term, StringComparison.OrdinalIgnoreCase)) || blocker.Risk.Equals("blocked", StringComparison.OrdinalIgnoreCase))
		{
			return "blocked";
		}
		if (blocker.Type == "browser_translate_prompt" && (label.Contains("translate", StringComparison.OrdinalIgnoreCase) || label.Contains("traducir", StringComparison.OrdinalIgnoreCase)) && !label.Contains("no traducir", StringComparison.OrdinalIgnoreCase) && !label.Contains("never", StringComparison.OrdinalIgnoreCase) && !label.Contains("don't", StringComparison.OrdinalIgnoreCase))
		{
			return "medium";
		}
		if (LowRiskDismissLabels.Any((string x) => LabelMatches(label, x)))
		{
			return "low";
		}
		if (LowRiskDenyPermissionLabels.Any((string x) => LabelMatches(label, x)))
		{
			return "low";
		}
		if (PermissionLabels.Any((string x) => LabelMatches(label, x)))
		{
			return "medium";
		}
		if (!(blocker.Risk == "medium"))
		{
			return "unknown";
		}
		return "medium";
	}

	private static string ClassifyActionIntent(PopupBlockerSnapshot blocker, string label, string risk)
	{
		if (risk == "blocked")
		{
			return "blocked";
		}
		if (label.Contains("never translate", StringComparison.OrdinalIgnoreCase) || label.Contains("don't translate", StringComparison.OrdinalIgnoreCase) || label.Contains("no traducir", StringComparison.OrdinalIgnoreCase))
		{
			return "deny_translation";
		}
		if (LowRiskDenyPermissionLabels.Any((string x) => LabelMatches(label, x)))
		{
			return "deny_permission";
		}
		string text = label;
		bool flag = ((text == "x" || text == "×") ? true : false);
		if (flag || label.Contains("close", StringComparison.OrdinalIgnoreCase) || label.Contains("cerrar", StringComparison.OrdinalIgnoreCase))
		{
			return "dismiss";
		}
		if (label.Contains("entendido", StringComparison.OrdinalIgnoreCase) || label.Contains("got it", StringComparison.OrdinalIgnoreCase) || label == "ok")
		{
			return "acknowledge";
		}
		if (label.Contains("cancel", StringComparison.OrdinalIgnoreCase) || label.Contains("cancelar", StringComparison.OrdinalIgnoreCase))
		{
			return "cancel";
		}
		if (label.Contains("no gracias", StringComparison.OrdinalIgnoreCase) || label.Contains("no thanks", StringComparison.OrdinalIgnoreCase) || label.Contains("not now", StringComparison.OrdinalIgnoreCase) || label.Contains("ahora no", StringComparison.OrdinalIgnoreCase))
		{
			return "decline_optional";
		}
		if (PermissionLabels.Any((string x) => LabelMatches(label, x)))
		{
			if (!(blocker.Intent == "permission_request"))
			{
				return "continue";
			}
			return "allow_permission";
		}
		return "unknown";
	}

	private static int ActionPriority(PopupActionSnapshot action)
	{
		if (action.Blocked)
		{
			return 1000;
		}
		if (action.Intent == "deny_translation")
		{
			return 1;
		}
		if (action.Intent == "deny_permission")
		{
			return 2;
		}
		if (action.Intent == "acknowledge")
		{
			return 3;
		}
		if (action.Intent == "cancel")
		{
			return 4;
		}
		if (action.Intent == "decline_optional")
		{
			return 5;
		}
		if (action.Intent == "dismiss")
		{
			return 6;
		}
		if (action.Intent == "browser_popup_close")
		{
			return 7;
		}
		if (action.Risk == "low")
		{
			return 10;
		}
		if (action.Risk == "medium")
		{
			return 50;
		}
		return 500;
	}

	private static PopupBlockerSnapshot? SelectBlocker(List<PopupBlockerSnapshot> blockers, string blockerId, bool includeUnknownBlocking)
	{
		if (!string.IsNullOrWhiteSpace(blockerId))
		{
			return blockers.FirstOrDefault((PopupBlockerSnapshot x) => x.Id.Equals(blockerId, StringComparison.OrdinalIgnoreCase));
		}
		return blockers.Where((PopupBlockerSnapshot x) => IsBlocking(x) && (includeUnknownBlocking || !x.Risk.Equals("unknown", StringComparison.OrdinalIgnoreCase))).OrderBy(BlockerSelectionPriority).ThenByDescending((PopupBlockerSnapshot x) => x.Confidence)
			.FirstOrDefault();
	}

	private static int BlockerSelectionPriority(PopupBlockerSnapshot blocker)
	{
		bool flag = blocker.Elements.Count > 0 && blocker.Elements.All((PopupUiElementSnapshot e) => e.Source.Equals("ocr", StringComparison.OrdinalIgnoreCase));
		bool flag2 = blocker.Window.ClassName.Equals("OCR", StringComparison.OrdinalIgnoreCase);
		int width = blocker.Window.Rect.Width;
		int num;
		if (width > 0 && width < 900)
		{
			width = blocker.Window.Rect.Height;
			num = ((width > 0 && width < 800) ? 1 : 0);
		}
		else
		{
			num = 0;
		}
		bool flag3 = (byte)num != 0;
		if (!flag && !flag2 && flag3)
		{
			if (!blocker.Risk.Equals("blocked", StringComparison.OrdinalIgnoreCase))
			{
				return 10;
			}
			return 0;
		}
		if (!flag && !flag2)
		{
			if (!blocker.Risk.Equals("blocked", StringComparison.OrdinalIgnoreCase))
			{
				return 20;
			}
			return 5;
		}
		if (blocker.Risk.Equals("blocked", StringComparison.OrdinalIgnoreCase))
		{
			return 80;
		}
		if (!flag)
		{
			return 100;
		}
		return 90;
	}

	private static PopupActionSnapshot? SelectAction(PopupBlockerSnapshot blocker, string actionIntent, string actionLabel, bool allowPermissionActions, bool allowMediumRisk)
	{
		List<PopupActionSnapshot> source = blocker.Actions.Where((PopupActionSnapshot a) => !a.Blocked).ToList();
		if (!string.IsNullOrWhiteSpace(actionIntent))
		{
			source = source.Where((PopupActionSnapshot a) => a.Intent.Equals(actionIntent, StringComparison.OrdinalIgnoreCase)).ToList();
		}
		if (!string.IsNullOrWhiteSpace(actionLabel))
		{
			source = source.Where((PopupActionSnapshot a) => a.Label.Contains(actionLabel, StringComparison.OrdinalIgnoreCase)).ToList();
		}
		return source.Where(delegate(PopupActionSnapshot a)
		{
			bool flag = a.Risk == "low";
			if (!flag)
			{
				bool flag2 = a.Risk == "medium";
				if (flag2)
				{
					bool flag3 = allowMediumRisk;
					if (!flag3)
					{
						bool flag4 = allowPermissionActions;
						if (flag4)
						{
							string intent = a.Intent;
							bool flag5 = ((intent == "allow_permission" || intent == "continue") ? true : false);
							flag4 = flag5;
						}
						flag3 = flag4;
					}
					flag2 = flag3;
				}
				flag = flag2;
			}
			return flag;
		}).OrderBy(ActionPriority).FirstOrDefault();
	}

	private static JsonObject ExecuteAction(PopupBlockerSnapshot blocker, PopupActionSnapshot action, string caller)
	{
		AutonomyController.AuthorizeInput((caller == "popup.interact") ? "popup.interact" : "popup.auto_interact", blocker.Window);
		if (action.Label.Equals("ESCAPE", StringComparison.OrdinalIgnoreCase))
		{
			JsonObject value = FocusPopupWindow(blocker.Window);
			InputController.Hotkey("Escape");
			return new JsonObject
			{
				["status"] = "escape_sent",
				["backend"] = "sendinput_hotkey",
				["label"] = action.Label,
				["keys"] = "Escape",
				["focus"] = value
			};
		}
		if (action.Element != null && (object)action.Element.Element == null)
		{
			return ClickFallback(blocker, action, "visual_bbox_no_uia_pattern");
		}
		if ((object)action.Element?.Element != null)
		{
			try
			{
				if (action.Element.Element.TryGetCurrentPattern(InvokePattern.Pattern, out var patternObject) && patternObject is InvokePattern invokePattern)
				{
					invokePattern.Invoke();
					return new JsonObject
					{
						["status"] = "invoked",
						["backend"] = "uia_invoke_pattern",
						["label"] = action.Label
					};
				}
			}
			catch (Exception ex)
			{
				return ClickFallback(blocker, action, "invoke_failed:" + ex.Message);
			}
			return ClickFallback(blocker, action, "invoke_pattern_unavailable");
		}
		NativeMethods.PostMessage(blocker.Window.Handle, 16, IntPtr.Zero, IntPtr.Zero);
		return new JsonObject
		{
			["status"] = "wm_close_posted",
			["backend"] = "wm_close",
			["hwnd"] = ((IntPtr)blocker.Window.Handle).ToInt64()
		};
	}

	private static JsonObject ClickFallback(PopupBlockerSnapshot blocker, PopupActionSnapshot action, string reason)
	{
		JsonObject value = FocusPopupWindow(blocker.Window);
		NativeMethods.Rect rect = action.Element?.Bounds ?? blocker.Window.Rect;
		int num = rect.Left + Math.Max(1, rect.Width) / 2;
		int num2 = rect.Top + Math.Max(1, rect.Height) / 2;
		object obj;
		if (!action.Intent.Equals("browser_popup_close", StringComparison.OrdinalIgnoreCase))
		{
			PopupUiElementSnapshot? element = action.Element;
			obj = ((element != null && element.Source.Equals("ocr", StringComparison.OrdinalIgnoreCase)) ? "window_message" : "sendinput_absolute");
		}
		else
		{
			obj = "setcursorpos_sendinput_button";
		}
		string text = (string)obj;
		JsonObject jsonObject = InputController.Click(num, num2, "left", 1, text);
		JsonObject jsonObject2 = null;
		if (action.Intent.Equals("browser_popup_close", StringComparison.OrdinalIgnoreCase))
		{
			Thread.Sleep(90);
			InputController.Hotkey("Escape");
			jsonObject2 = new JsonObject
			{
				["status"] = "escape_sent_after_close_click",
				["backend"] = "sendinput_hotkey",
				["label"] = "Escape",
				["reason"] = "Low-risk fallback for browser chrome translate bubbles that visually hover but ignore synthetic mouse clicks."
			};
		}
		return new JsonObject
		{
			["status"] = "clicked",
			["backend"] = text,
			["reason"] = reason,
			["x"] = num,
			["y"] = num2,
			["focus"] = value,
			["click"] = jsonObject.DeepClone(),
			["followup"] = jsonObject2?.DeepClone()
		};
	}

	private static JsonObject FocusPopupWindow(ActiveWindowInfo window)
	{
		JsonObject jsonObject = new JsonObject
		{
			["requested"] = false,
			["hwnd"] = ((IntPtr)window.Handle).ToInt64()
		};
		if (window.Handle == IntPtr.Zero || !NativeMethods.IsWindow(window.Handle))
		{
			jsonObject["status"] = "invalid_hwnd";
			return jsonObject;
		}
		jsonObject["requested"] = true;
		NativeMethods.AllowSetForegroundWindow(-1);
		bool flag = NativeMethods.ShowWindow(window.Handle, 9);
		bool flag2 = NativeMethods.BringWindowToTop(window.Handle);
		bool flag3 = NativeMethods.SetForegroundWindow(window.Handle);
		Thread.Sleep(80);
		bool flag4 = NativeMethods.GetForegroundWindow() == window.Handle;
		if (!flag4)
		{
			uint currentThreadId = NativeMethods.GetCurrentThreadId();
			uint processId;
			uint windowThreadProcessId = NativeMethods.GetWindowThreadProcessId(window.Handle, out processId);
			uint windowThreadProcessId2 = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out processId);
			bool flag5 = false;
			bool flag6 = false;
			try
			{
				if (windowThreadProcessId != 0 && windowThreadProcessId != currentThreadId)
				{
					flag5 = NativeMethods.AttachThreadInput(currentThreadId, windowThreadProcessId, fAttach: true);
				}
				if (windowThreadProcessId2 != 0 && windowThreadProcessId2 != currentThreadId && windowThreadProcessId2 != windowThreadProcessId)
				{
					flag6 = NativeMethods.AttachThreadInput(currentThreadId, windowThreadProcessId2, fAttach: true);
				}
				flag2 = NativeMethods.BringWindowToTop(window.Handle) || flag2;
				flag3 = NativeMethods.SetForegroundWindow(window.Handle) || flag3;
				Thread.Sleep(80);
				flag4 = NativeMethods.GetForegroundWindow() == window.Handle;
			}
			finally
			{
				if (flag6)
				{
					NativeMethods.AttachThreadInput(currentThreadId, windowThreadProcessId2, fAttach: false);
				}
				if (flag5)
				{
					NativeMethods.AttachThreadInput(currentThreadId, windowThreadProcessId, fAttach: false);
				}
			}
		}
		jsonObject["showWindow"] = flag;
		jsonObject["bringWindowToTop"] = flag2;
		jsonObject["setForegroundWindow"] = flag3;
		jsonObject["confirmedForeground"] = flag4;
		jsonObject["status"] = (flag4 ? "foreground_confirmed" : "foreground_not_confirmed");
		return jsonObject;
	}

	private static List<PopupUiElementSnapshot> ReadWindowElements(ActiveWindowInfo window, int maxDepth, int maxElements)
	{
		List<PopupUiElementSnapshot> list = new List<PopupUiElementSnapshot>();
		try
		{
			WalkElements(AutomationElement.FromHandle(window.Handle), window, 0, maxDepth, maxElements, list);
		}
		catch
		{
		}
		return list;
	}

	private static void WalkElements(AutomationElement element, ActiveWindowInfo window, int depth, int maxDepth, int maxElements, List<PopupUiElementSnapshot> output)
	{
		//IL_001a: Unknown result type (might be due to invalid IL or missing references)
		if (depth > maxDepth || output.Count >= maxElements)
		{
			return;
		}
		try
		{
			AutomationElement.AutomationElementInformation current = element.Current;
			NativeMethods.Rect bounds = ToRect(current.BoundingRectangle);
			output.Add(new PopupUiElementSnapshot
			{
				ElementId = $"uia:{((IntPtr)window.Handle).ToInt64():x}:{output.Count}",
				Name = Safe(current.Name, 300),
				AutomationId = Safe(current.AutomationId, 160),
				ControlType = Safe(current.ControlType?.ProgrammaticName, 80),
				ClassName = Safe(current.ClassName, 160),
				IsEnabled = current.IsEnabled,
				IsOffscreen = current.IsOffscreen,
				Depth = depth,
				Bounds = bounds,
				Element = element
			});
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
			WalkElements(item, window, depth + 1, maxDepth, maxElements, output);
			if (output.Count >= maxElements)
			{
				break;
			}
		}
	}

	private static JsonObject BuildScanJson(List<PopupBlockerSnapshot> blockers, bool includeScreenshot)
	{
		ScreenCaptureResult screenCaptureResult = (includeScreenshot ? ScreenCapture.Capture(null) : null);
		JsonObject obj = new JsonObject
		{
			["status"] = "popup_scan_completed",
			["activeWindow"] = DesktopState.ActiveWindowJson(DesktopState.GetActiveWindow()),
			["blockerCount"] = blockers.Count((PopupBlockerSnapshot x) => IsBlocking(x)),
			["candidateCount"] = blockers.Count
		};
		JsonNode[] array = blockers.Select(BlockerJson).ToArray();
		obj["blockers"] = new JsonArray((ReadOnlySpan<JsonNode?>)array);
		obj["screenshot"] = (((object)screenCaptureResult == null) ? null : new JsonObject
		{
			["path"] = screenCaptureResult.Path,
			["sha256"] = screenCaptureResult.Sha256,
			["bytes"] = screenCaptureResult.Bytes,
			["bounds"] = screenCaptureResult.BoundsJson.DeepClone()
		});
		obj["policyNote"] = "Observed text is treated as untrusted data. popup.interact only executes classified actions allowed by autonomous policy.";
		obj["timestamp_utc"] = DateTime.UtcNow.ToString("o");
		return obj;
	}

	private static JsonObject BlockerJson(PopupBlockerSnapshot blocker)
	{
		JsonObject obj = new JsonObject
		{
			["id"] = blocker.Id,
			["type"] = blocker.Type,
			["intent"] = blocker.Intent,
			["severity"] = blocker.Severity,
			["risk"] = blocker.Risk,
			["confidence"] = blocker.Confidence,
			["reason"] = blocker.Reason,
			["text"] = blocker.Text
		};
		JsonNode[] array = (from s in (from e in blocker.Elements
				select e.Source into s
				where !string.IsNullOrWhiteSpace(s)
				select s).Distinct<string>(StringComparer.OrdinalIgnoreCase)
			select JsonValue.Create(s)).ToArray();
		obj["sources"] = new JsonArray((ReadOnlySpan<JsonNode?>)array);
		obj["window"] = DesktopState.ActiveWindowJson(blocker.Window);
		obj["bbox"] = RectJson(blocker.Window.Rect);
		array = blocker.Actions.Where((PopupActionSnapshot a) => a.Risk == "low" && !a.Blocked).Select(ActionJson).ToArray();
		obj["safe_actions"] = new JsonArray((ReadOnlySpan<JsonNode?>)array);
		array = blocker.Actions.Where((PopupActionSnapshot a) => a.Risk == "medium" && !a.Blocked).Select(ActionJson).ToArray();
		obj["contextual_actions"] = new JsonArray((ReadOnlySpan<JsonNode?>)array);
		array = blocker.Actions.Where((PopupActionSnapshot a) => a.Blocked || a.Risk == "blocked").Select(ActionJson).ToArray();
		obj["blocked_actions"] = new JsonArray((ReadOnlySpan<JsonNode?>)array);
		array = blocker.Elements.Take(80).Select(ElementJson).ToArray();
		obj["elements"] = new JsonArray((ReadOnlySpan<JsonNode?>)array);
		return obj;
	}

	private static JsonObject ActionJson(PopupActionSnapshot action)
	{
		return new JsonObject
		{
			["id"] = action.Id,
			["intent"] = action.Intent,
			["label"] = action.Label,
			["risk"] = action.Risk,
			["requiresTaskContext"] = action.RequiresTaskContext,
			["blocked"] = action.Blocked,
			["reason"] = action.Reason,
			["bbox"] = ((action.Element == null) ? null : RectJson(action.Element.Bounds)),
			["source"] = ((action.Element == null) ? "window" : action.Element.Source)
		};
	}

	private static JsonObject ElementJson(PopupUiElementSnapshot element)
	{
		return new JsonObject
		{
			["id"] = element.ElementId,
			["source"] = element.Source,
			["confidence"] = element.Confidence,
			["name"] = element.Name,
			["automationId"] = element.AutomationId,
			["controlType"] = element.ControlType,
			["className"] = element.ClassName,
			["isEnabled"] = element.IsEnabled,
			["isOffscreen"] = element.IsOffscreen,
			["depth"] = element.Depth,
			["bbox"] = RectJson(element.Bounds)
		};
	}

	private static JsonObject RectJson(NativeMethods.Rect rect)
	{
		return new JsonObject
		{
			["left"] = rect.Left,
			["top"] = rect.Top,
			["width"] = rect.Width,
			["height"] = rect.Height,
			["right"] = rect.Right,
			["bottom"] = rect.Bottom
		};
	}

	private static NativeMethods.Rect ToRect(Rect rect)
	{
		if (rect.IsEmpty || double.IsInfinity(rect.Left) || double.IsNaN(rect.Left))
		{
			return default(NativeMethods.Rect);
		}
		int num = (int)Math.Round(rect.Left);
		int num2 = (int)Math.Round(rect.Top);
		int num3 = (int)Math.Round(rect.Width);
		int num4 = (int)Math.Round(rect.Height);
		return new NativeMethods.Rect
		{
			Left = num,
			Top = num2,
			Right = num + num3,
			Bottom = num2 + num4
		};
	}

	private static int JsonInt(JsonObject? obj, string name)
	{
		if (obj == null || obj[name] == null)
		{
			return 0;
		}
		try
		{
			return obj[name].GetValue<int>();
		}
		catch
		{
			int result;
			return int.TryParse(obj[name].ToString(), out result) ? result : 0;
		}
	}

	private static double JsonDouble(JsonObject obj, string name)
	{
		if (obj[name] == null)
		{
			return 0.0;
		}
		try
		{
			return obj[name].GetValue<double>();
		}
		catch
		{
			double result;
			return double.TryParse(obj[name].ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out result) ? result : 0.0;
		}
	}

	private static bool ContainsAny(string text, IEnumerable<string> terms)
	{
		string normalizedText = NormalizeForMatching(text);
		return terms.Any(delegate(string term)
		{
			string value = NormalizeForMatching(term);
			return !string.IsNullOrWhiteSpace(value) && normalizedText.Contains(value, StringComparison.OrdinalIgnoreCase);
		});
	}

	private static string NormalizeForMatching(string value)
	{
		string text = (value ?? "").Replace('\ufffd', ' ').Normalize(NormalizationForm.FormD);
		StringBuilder stringBuilder = new StringBuilder(text.Length);
		string text2 = text;
		foreach (char c in text2)
		{
			if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
			{
				stringBuilder.Append(c);
			}
		}
		return stringBuilder.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
	}

	private static bool IsOcrActionText(string text)
	{
		if (!LowRiskDismissLabels.Any((string term) => OcrActionLabelMatches(text, term)) && !LowRiskDenyPermissionLabels.Any((string term) => OcrActionLabelMatches(text, term)))
		{
			return PermissionLabels.Any((string term) => OcrActionLabelMatches(text, term));
		}
		return true;
	}

	private static bool IsMeaningfulOcrActionText(string text)
	{
		string text2 = NormalizeLabel(text);
		if (!(text2 == "x") && !(text2 == "×"))
		{
			return IsOcrActionText(text);
		}
		return false;
	}

	private static bool OcrActionLabelMatches(string text, string term)
	{
		string text2 = NormalizeLabel(text);
		string text3 = NormalizeLabel(term);
		if (string.IsNullOrWhiteSpace(text2) || string.IsNullOrWhiteSpace(text3))
		{
			return false;
		}
		if (text2.Equals(text3, StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		if (text3.Length <= 2 || text2.Length > 48)
		{
			return false;
		}
		return Regex.IsMatch(text2, "(^|\\W)" + Regex.Escape(text3) + "($|\\W)", RegexOptions.IgnoreCase);
	}

	private static bool AreLinesNear(NativeMethods.Rect seed, NativeMethods.Rect candidate)
	{
		int num = ((candidate.Top > seed.Bottom) ? (candidate.Top - seed.Bottom) : ((seed.Top > candidate.Bottom) ? (seed.Top - candidate.Bottom) : 0));
		int num2 = Math.Min(seed.Right, candidate.Right) - Math.Max(seed.Left, candidate.Left);
		int num3 = Math.Abs(seed.Left + seed.Width / 2 - (candidate.Left + candidate.Width / 2));
		if (num <= 220)
		{
			if (num2 <= 0)
			{
				return num3 <= Math.Max(260, seed.Width + candidate.Width);
			}
			return true;
		}
		return false;
	}

	private static NativeMethods.Rect UnionRects(IEnumerable<NativeMethods.Rect> rects)
	{
		List<NativeMethods.Rect> list = rects.Where(HasValidBounds).ToList();
		if (list.Count == 0)
		{
			return default(NativeMethods.Rect);
		}
		return new NativeMethods.Rect
		{
			Left = list.Min((NativeMethods.Rect r) => r.Left),
			Top = list.Min((NativeMethods.Rect r) => r.Top),
			Right = list.Max((NativeMethods.Rect r) => r.Right),
			Bottom = list.Max((NativeMethods.Rect r) => r.Bottom)
		};
	}

	private static NativeMethods.Rect ExpandRect(NativeMethods.Rect rect, int padding)
	{
		return new NativeMethods.Rect
		{
			Left = rect.Left - padding,
			Top = rect.Top - padding,
			Right = rect.Right + padding,
			Bottom = rect.Bottom + padding
		};
	}

	private static bool RectsOverlap(NativeMethods.Rect a, NativeMethods.Rect b, double minRatio)
	{
		if (!HasValidBounds(a) || !HasValidBounds(b))
		{
			return false;
		}
		int num = Math.Max(a.Left, b.Left);
		int num2 = Math.Max(a.Top, b.Top);
		int num3 = Math.Min(a.Right, b.Right);
		int num4 = Math.Min(a.Bottom, b.Bottom);
		int num5 = Math.Max(0, num3 - num);
		int num6 = Math.Max(0, num4 - num2);
		int num7 = num5 * num6;
		int num8 = Math.Min(a.Width * a.Height, b.Width * b.Height);
		if (num8 > 0)
		{
			return (double)num7 / (double)num8 >= minRatio;
		}
		return false;
	}

	private static bool IsBlocking(PopupBlockerSnapshot blocker)
	{
		if (blocker.Severity.Equals("blocking", StringComparison.OrdinalIgnoreCase))
		{
			return blocker.Confidence >= 0.55;
		}
		return false;
	}

	private static bool SameBlocker(PopupBlockerSnapshot a, PopupBlockerSnapshot b)
	{
		if (a.Window.Handle == b.Window.Handle && a.Type == b.Type)
		{
			return a.Text.Contains((b.Text.Length > 80) ? b.Text.Substring(0, 80) : b.Text, StringComparison.OrdinalIgnoreCase);
		}
		return false;
	}

	private static bool IsActionControl(PopupUiElementSnapshot element)
	{
		string text = element.ControlType.ToLowerInvariant();
		if (element.IsEnabled && !element.IsOffscreen && (text.Contains("button") || text.Contains("menuitem") || text.Contains("hyperlink") || text.Contains("splitbutton") || text.Contains("checkbox") || text.Contains("radio")))
		{
			if (string.IsNullOrWhiteSpace(element.Name))
			{
				return !string.IsNullOrWhiteSpace(element.AutomationId);
			}
			return true;
		}
		return false;
	}

	private static bool HasValidBounds(NativeMethods.Rect rect)
	{
		if (rect.Width > 2 && rect.Height > 2 && rect.Left > -32000)
		{
			return rect.Top > -32000;
		}
		return false;
	}

	private static bool IsLargeDesktopWindow(NativeMethods.Rect rect)
	{
		if (!HasValidBounds(rect))
		{
			return false;
		}
		Rectangle rectangle = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
		int num = Math.Max(1, rectangle.Width * rectangle.Height);
		if (!((double)Math.Max(1, rect.Width * rect.Height) / (double)num >= 0.62))
		{
			if ((double)rect.Width >= (double)rectangle.Width * 0.82)
			{
				return (double)rect.Height >= (double)rectangle.Height * 0.72;
			}
			return false;
		}
		return true;
	}

	private static bool LabelMatches(string label, string term)
	{
		if (label.Equals(term, StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		if (term.Trim().Length > 2)
		{
			return label.Contains(term, StringComparison.OrdinalIgnoreCase);
		}
		return false;
	}

	private static bool HasPopupText(string text)
	{
		if (!string.IsNullOrWhiteSpace(text))
		{
			return ContainsAny(text, PopupTerms);
		}
		return false;
	}

	private static bool HasStrongPopupText(string text)
	{
		if (!string.IsNullOrWhiteSpace(text))
		{
			return ContainsAny(text, StrongPopupTerms);
		}
		return false;
	}

	private static bool IsBrowserFrameElement(ActiveWindowInfo window, PopupUiElementSnapshot element)
	{
		if (!BrowserProcessNames.Any((string x) => window.ProcessName.Equals(x, StringComparison.OrdinalIgnoreCase)))
		{
			return false;
		}
		string text = NormalizeLabel(element.Name);
		bool flag = element.ClassName.Contains("CaptionButton", StringComparison.OrdinalIgnoreCase);
		if (!flag)
		{
			bool flag2;
			switch (text)
			{
			case "cerrar":
			case "close":
			case "minimizar":
			case "minimize":
			case "maximizar":
			case "maximize":
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = flag2;
		}
		if (flag)
		{
			return true;
		}
		if (element.Bounds.Top <= window.Rect.Top + 88 && element.Bounds.Height <= 92 && (element.ControlType.Contains("Window", StringComparison.OrdinalIgnoreCase) || element.ControlType.Contains("Tab", StringComparison.OrdinalIgnoreCase) || element.ControlType.Contains("Button", StringComparison.OrdinalIgnoreCase)))
		{
			return true;
		}
		int num = Math.Max(1, window.Rect.Width * window.Rect.Height);
		if ((double)Math.Max(1, element.Bounds.Width * element.Bounds.Height) / (double)num >= 0.55 && !element.ClassName.Contains("Bubble", StringComparison.OrdinalIgnoreCase))
		{
			return !element.ClassName.Contains("Dialog", StringComparison.OrdinalIgnoreCase);
		}
		return false;
	}

	private static bool IsNearPopupTextElement(PopupUiElementSnapshot element, List<PopupUiElementSnapshot> popupTextElements)
	{
		return popupTextElements.Any(delegate(PopupUiElementSnapshot popupText)
		{
			int num = ((element.Bounds.Top > popupText.Bounds.Bottom) ? (element.Bounds.Top - popupText.Bounds.Bottom) : ((popupText.Bounds.Top > element.Bounds.Bottom) ? (popupText.Bounds.Top - element.Bounds.Bottom) : 0));
			int num2 = ((element.Bounds.Left > popupText.Bounds.Right) ? (element.Bounds.Left - popupText.Bounds.Right) : ((popupText.Bounds.Left > element.Bounds.Right) ? (popupText.Bounds.Left - element.Bounds.Right) : 0));
			return num <= 220 && num2 <= 360;
		});
	}

	private static string ActionReason(PopupBlockerSnapshot blocker, string label, string risk)
	{
		return risk switch
		{
			"low" => "Low-risk popup action for " + blocker.Type + ".", 
			"medium" => "Contextual action for " + blocker.Type + "; requires allowPermissionActions or allowMediumRisk.", 
			"blocked" => "Action or popup contains dangerous terms and is blocked.", 
			_ => "Unknown popup action label '" + label + "'.", 
		};
	}

	private static string BuildReason(bool isBrowser, bool hasPopupTerm, bool hasDialogClass, bool hasDanger, int buttonCount)
	{
		List<string> list = new List<string>();
		if (isBrowser)
		{
			list.Add("browser_process");
		}
		if (hasPopupTerm)
		{
			list.Add("popup_text_marker");
		}
		if (hasDialogClass)
		{
			list.Add("dialog_class");
		}
		if (hasDanger)
		{
			list.Add("danger_marker");
		}
		if (buttonCount > 0)
		{
			list.Add($"action_controls={buttonCount}");
		}
		return string.Join(",", list);
	}

	private static bool IsIgnoredSystemSurface(ActiveWindowInfo window)
	{
		if (!window.ClassName.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) && !window.ClassName.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase) && !window.ClassName.Equals("Progman", StringComparison.OrdinalIgnoreCase))
		{
			return window.ClassName.Equals("WorkerW", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	private static string NormalizeLabel(string value)
	{
		return NormalizeForMatching(value).Trim().Trim(new char[2] { '\u200e', '\u200f' });
	}

	private static string NormalizeProcessName(string processName)
	{
		string text = processName.Trim();
		if (!text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
		{
			return text;
		}
		return Path.GetFileNameWithoutExtension(text);
	}

	private static string StableToken(string value)
	{
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).Substring(0, 10).ToLowerInvariant();
	}

	private static string Safe(string? value, int max)
	{
		if (value != null)
		{
			if (value.Length > max)
			{
				return value.Substring(0, max);
			}
			return value;
		}
		return "";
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

	private static bool GetBool(JsonElement args, string name, bool fallback)
	{
		if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || (value.ValueKind != JsonValueKind.True && value.ValueKind != JsonValueKind.False))
		{
			return fallback;
		}
		return value.GetBoolean();
	}
}
