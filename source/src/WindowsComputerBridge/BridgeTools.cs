using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Forms;

namespace WindowsComputerBridge;

internal static class BridgeTools
{
	private sealed record InputAttemptOutcome(JsonObject Payload, bool Interrupted, bool HumanInterruptionDetected, bool WindowInterruptionDetected, long? WindowHandle, int TypedChars);

	private sealed record AutomationMatch(AutomationElement? Element, string Name, string ControlType, string AutomationId, string ClassName, Rect Bounds, double Score);

	public static Task<JsonObject> StatusAsync()
	{
		BridgePolicy bridgePolicy = PolicyStore.Load();
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		JsonObject result = new JsonObject
		{
			["bridge"] = "windows-computer-bridge",
			["version"] = BridgeInfo.Version,
			["root"] = RuntimePaths.Root,
			["policyPath"] = RuntimePaths.PolicyPath,
			["logDir"] = RuntimePaths.LogDir,
			["screenshotDir"] = RuntimePaths.ScreenshotDir,
			["inputMode"] = bridgePolicy.InputMode,
			["streamUrl"] = MjpegStreamServer.CurrentUrl,
			["activeWindow"] = DesktopState.ActiveWindowJson(activeWindow)
		};
		AuditLog.Write("bridge_status", new
		{
			activeWindow = activeWindow?.Title
		});
		return Task.FromResult(result);
	}

	public static Task<JsonObject> ObserveAsync(JsonElement args)
	{
		bool flag = GetBool(args, "includeImage", fallback: false);
		bool flag2 = GetBool(args, "activeWindowOnly", fallback: false);
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		ScreenCaptureResult screenCaptureResult = ScreenCapture.Capture(flag2 ? activeWindow : null);
		System.Drawing.Point position = Cursor.Position;
		JsonObject jsonObject = new JsonObject
		{
			["activeWindow"] = DesktopState.ActiveWindowJson(activeWindow),
			["cursor"] = new JsonObject
			{
				["x"] = position.X,
				["y"] = position.Y
			},
			["screenshotPath"] = screenCaptureResult.Path,
			["screenshotSha256"] = screenCaptureResult.Sha256,
			["screenshotBytes"] = screenCaptureResult.Bytes,
			["bounds"] = screenCaptureResult.BoundsJson
		};
		if (flag)
		{
			jsonObject["inlineImageBase64"] = Convert.ToBase64String(File.ReadAllBytes(screenCaptureResult.Path));
		}
		AuditLog.Write("observe", new
		{
			includeImage = flag,
			activeWindowOnly = flag2,
			screenshotPath = screenCaptureResult.Path,
			screenshotSha256 = screenCaptureResult.Sha256,
			activeWindow = activeWindow?.Title
		});
		return Task.FromResult(jsonObject);
	}

	public static Task<JsonObject> AccessibilityTreeAsync(JsonElement args)
	{
		BridgePolicy bridgePolicy = PolicyStore.Load();
		int num = GetInt(args, "maxDepth", bridgePolicy.MaxTreeDepth);
		int num2 = GetInt(args, "maxElements", bridgePolicy.MaxUiElements);
		WindowTarget windowTarget = TargetFromArgs(args);
		ActiveWindowInfo activeWindowInfo = null;
		activeWindowInfo = ((string.IsNullOrWhiteSpace(windowTarget.ProcessName) && string.IsNullOrWhiteSpace(windowTarget.TitleContains) && !windowTarget.Handle.HasValue) ? DesktopState.GetActiveWindow() : (windowTarget.Handle.HasValue ? DesktopState.FindWindowByHandle(new IntPtr(windowTarget.Handle.Value)) : DesktopState.FindWindow(windowTarget.ProcessName, windowTarget.TitleContains)));
		List<JsonNode> list = AccessibilityReader.ReadWindow(activeWindowInfo, num, num2);
		JsonObject result = new JsonObject
		{
			["targetWindow"] = DesktopState.ActiveWindowJson(activeWindowInfo),
			["activeWindow"] = DesktopState.ActiveWindowJson(DesktopState.GetActiveWindow()),
			["maxDepth"] = num,
			["maxElements"] = num2,
			["returnedElements"] = list.Count,
			["elements"] = new JsonArray(list.Select((JsonNode x) => x).ToArray())
		};
		AuditLog.Write("get_accessibility_tree", new
		{
			maxDepth = num,
			maxElements = num2,
			returnedElements = list.Count,
			targetWindow = activeWindowInfo?.Title,
			activeWindow = DesktopState.GetActiveWindow()?.Title
		});
		return Task.FromResult(result);
	}

	public static JsonObject WindowVerifyForeground(JsonElement args)
	{
		WindowTarget windowTarget = TargetFromArgs(args);
		ActiveWindowInfo activeWindowInfo = DesktopState.FindWindow(windowTarget.ProcessName, windowTarget.TitleContains);
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		bool flag = (object)activeWindowInfo != null && (object)activeWindow != null && activeWindowInfo.Handle == activeWindow.Handle;
		JsonObject jsonObject = new JsonObject
		{
			["confirmed"] = flag,
			["targetWindow"] = DesktopState.ActiveWindowJson(activeWindowInfo),
			["activeWindow"] = DesktopState.ActiveWindowJson(activeWindow)
		};
		AuditLog.Write("window.verify_foreground", jsonObject);
		return jsonObject;
	}

	public static async Task<JsonObject> WindowWaitForWindowAsync(JsonElement args)
	{
		string processName = GetString(args, "processName", "");
		string titleContains = GetString(args, "titleContains", "");
		int waitMs = Math.Clamp(GetInt(args, "waitMs", 10000), 500, 60000);
		DateTime deadline = DateTime.UtcNow.AddMilliseconds(waitMs);
		ActiveWindowInfo window = null;
		while (DateTime.UtcNow < deadline)
		{
			window = DesktopState.FindWindow(processName, titleContains);
			if ((object)window != null)
			{
				break;
			}
			await Task.Delay(250);
		}
		JsonObject jsonObject = new JsonObject
		{
			["found"] = (object)window != null,
			["window"] = DesktopState.ActiveWindowJson(window),
			["waitMs"] = waitMs
		};
		AuditLog.Write("window.wait_for_window", jsonObject);
		return jsonObject;
	}

	public static JsonObject DesktopShowDesktop(JsonElement args)
	{
		InputController.Hotkey("win+d");
		Thread.Sleep(Math.Clamp(GetInt(args, "waitMs", 500), 100, 5000));
		JsonObject jsonObject = Ok("desktop_shown", new JsonObject { ["activeWindow"] = DesktopState.ActiveWindowJson(DesktopState.GetActiveWindow()) });
		AuditLog.Write("desktop.show_desktop", jsonObject);
		return jsonObject;
	}

	public static JsonObject DesktopGetForegroundWindow()
	{
		return VisualDetectActiveWindow();
	}

	public static JsonObject UiFindControl(JsonElement args)
	{
		//IL_0139: Unknown result type (might be due to invalid IL or missing references)
		//IL_013e: Unknown result type (might be due to invalid IL or missing references)
		//IL_015e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0163: Unknown result type (might be due to invalid IL or missing references)
		//IL_0183: Unknown result type (might be due to invalid IL or missing references)
		//IL_0188: Unknown result type (might be due to invalid IL or missing references)
		//IL_01a8: Unknown result type (might be due to invalid IL or missing references)
		//IL_01ad: Unknown result type (might be due to invalid IL or missing references)
		string nameContains = GetString(args, "name", "");
		string automationId = GetString(args, "automationId", "");
		string controlType = GetString(args, "controlType", "");
		long result;
		AutomationMatch automationMatch = ((!long.TryParse(GetString(args, "hwnd", ""), out result)) ? FindAutomationElementInDesktop(nameContains, automationId, controlType) : FindAutomationElement(new IntPtr(result), nameContains, automationId, controlType));
		if ((object)automationMatch.Element == null)
		{
			return new JsonObject { ["found"] = false };
		}
		JsonObject obj = new JsonObject { ["found"] = true };
		JsonObject obj2 = new JsonObject
		{
			["name"] = automationMatch.Name,
			["controlType"] = automationMatch.ControlType,
			["automationId"] = automationMatch.AutomationId,
			["className"] = automationMatch.ClassName
		};
		JsonObject jsonObject = new JsonObject();
		Rect bounds = automationMatch.Bounds;
		jsonObject["left"] = (int)Math.Round(bounds.Left);
		bounds = automationMatch.Bounds;
		jsonObject["top"] = (int)Math.Round(bounds.Top);
		bounds = automationMatch.Bounds;
		jsonObject["width"] = (int)Math.Round(bounds.Width);
		bounds = automationMatch.Bounds;
		jsonObject["height"] = (int)Math.Round(bounds.Height);
		obj2["bounds"] = jsonObject;
		obj["element"] = obj2;
		return obj;
	}

	public static JsonObject UiInvokeControl(JsonElement args)
	{
		JsonObject jsonObject = UiFindControl(args);
		JsonNode? jsonNode = jsonObject["found"];
		if (jsonNode == null || !jsonNode.GetValue<bool>())
		{
			return jsonObject;
		}
		long result;
		AutomationMatch automationMatch = ((!long.TryParse(GetString(args, "hwnd", ""), out result)) ? FindAutomationElementInDesktop(GetString(args, "name", ""), GetString(args, "automationId", ""), GetString(args, "controlType", "")) : FindAutomationElement(new IntPtr(result), GetString(args, "name", ""), GetString(args, "automationId", ""), GetString(args, "controlType", "")));
		if ((object)automationMatch.Element == null)
		{
			return new JsonObject { ["status"] = "failed_to_refind" };
		}
		string patternName;
		string status;
		JsonObject jsonObject2 = TryRunAutomationClickPattern(automationMatch.Element, out patternName, out status);
		AuditLog.Write("ui.invoke_control", jsonObject2);
		return jsonObject2;
	}

	public static JsonObject UiOpenMenu(JsonElement args)
	{
		string text = RequireString(args, "menuName");
		List<string> list = new List<string> { text };
		if (text.Equals("Archivo", StringComparison.OrdinalIgnoreCase))
		{
			list.Add("File");
		}
		if (text.Equals("File", StringComparison.OrdinalIgnoreCase))
		{
			list.Add("Archivo");
		}
		if (text.Equals("Editar", StringComparison.OrdinalIgnoreCase))
		{
			list.Add("Edit");
		}
		if (text.Equals("Edit", StringComparison.OrdinalIgnoreCase))
		{
			list.Add("Editar");
		}
		McpException ex = null;
		foreach (string item in list)
		{
			try
			{
				return UiaClick(new JsonObject
				{
					["name"] = item,
					["controlType"] = "MenuItem"
				}.Deserialize<JsonElement>());
			}
			catch (McpException ex2)
			{
				ex = ex2;
			}
		}
		throw ex ?? new McpException(-32230, "Menu not found.");
	}

	public static JsonObject UiClickMenuItem(JsonElement args)
	{
		string text = RequireString(args, "itemName");
		List<string> list = new List<string> { text };
		if (text.Equals("Guardar", StringComparison.OrdinalIgnoreCase))
		{
			list.Add("Save");
		}
		if (text.Equals("Save", StringComparison.OrdinalIgnoreCase))
		{
			list.Add("Guardar");
		}
		if (text.Equals("Abrir", StringComparison.OrdinalIgnoreCase))
		{
			list.Add("Open");
		}
		if (text.Equals("Open", StringComparison.OrdinalIgnoreCase))
		{
			list.Add("Abrir");
		}
		McpException ex = null;
		foreach (string item in list)
		{
			try
			{
				return UiaClick(new JsonObject
				{
					["name"] = item,
					["controlType"] = "MenuItem",
					["preserveTransientUi"] = true
				}.Deserialize<JsonElement>());
			}
			catch (McpException ex2)
			{
				ex = ex2;
			}
		}
		throw ex ?? new McpException(-32230, "Menu item not found.");
	}

	public static JsonObject DialogFindOpenDialog(JsonElement args)
	{
		string processName = GetString(args, "processName", "");
		ActiveWindowInfo activeWindowInfo = DesktopState.FindWindow(processName, "Abrir");
		if ((object)activeWindowInfo == null)
		{
			activeWindowInfo = DesktopState.FindWindow(processName, "Open");
		}
		return new JsonObject
		{
			["found"] = (object)activeWindowInfo != null,
			["window"] = DesktopState.ActiveWindowJson(activeWindowInfo)
		};
	}

	public static JsonObject DialogFindSaveDialog(JsonElement args)
	{
		string processName = GetString(args, "processName", "");
		ActiveWindowInfo activeWindowInfo = DesktopState.FindWindow(processName, "Guardar como");
		if ((object)activeWindowInfo == null)
		{
			activeWindowInfo = DesktopState.FindWindow(processName, "Save As");
		}
		return new JsonObject
		{
			["found"] = (object)activeWindowInfo != null,
			["window"] = DesktopState.ActiveWindowJson(activeWindowInfo)
		};
	}

	public static JsonObject DialogSetFilePath(JsonElement args)
	{
		string text = RequireString(args, "path");
		InputController.TypeText(text);
		return Ok("path_typed", new JsonObject { ["pathSha256"] = HashString(text) });
	}

	public static JsonObject DialogConfirm()
	{
		InputController.Hotkey("enter");
		return Ok("confirmed", new JsonObject());
	}

	public static JsonObject ExplorerOpenFolder(JsonElement args)
	{
		RequireString(args, "path");
		return DesktopOpenPath(args);
	}

	public static JsonObject ExplorerCreateFolder(JsonElement args)
	{
		string text = RequireString(args, "path");
		Directory.CreateDirectory(text);
		return Ok("folder_created", new JsonObject { ["path"] = text });
	}

	public static JsonObject ExplorerVerifyFileExists(JsonElement args)
	{
		string text = RequireString(args, "path");
		bool flag = File.Exists(text) || Directory.Exists(text);
		return new JsonObject
		{
			["exists"] = flag,
			["path"] = text
		};
	}

	public static JsonObject GetWindows(JsonElement args)
	{
		string titleContains = GetString(args, "titleContains", "");
		string processName = GetString(args, "processName", "");
		JsonNode[] array = (from x in Process.GetProcesses().Select(delegate(Process p)
			{
				try
				{
					if (p.MainWindowHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(p.MainWindowTitle))
					{
						return (JsonObject)null;
					}
					if (!string.IsNullOrWhiteSpace(processName) && !p.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase))
					{
						return (JsonObject)null;
					}
					if (!string.IsNullOrWhiteSpace(titleContains) && !p.MainWindowTitle.Contains(titleContains, StringComparison.OrdinalIgnoreCase))
					{
						return (JsonObject)null;
					}
					NativeMethods.Rect rectangle = default(NativeMethods.Rect);
					NativeMethods.GetWindowRect(p.MainWindowHandle, ref rectangle);
					return new JsonObject
					{
						["title"] = p.MainWindowTitle,
						["processName"] = p.ProcessName,
						["processId"] = p.Id,
						["handle"] = ((IntPtr)p.MainWindowHandle).ToInt64(),
						["bounds"] = new JsonObject
						{
							["left"] = rectangle.Left,
							["top"] = rectangle.Top,
							["width"] = rectangle.Width,
							["height"] = rectangle.Height
						}
					};
				}
				catch
				{
					return (JsonObject)null;
				}
			})
			where x != null
			select x).Cast<JsonNode>().ToArray();
		AuditLog.Write("get_windows", new
		{
			titleContains = titleContains,
			processName = processName,
			count = array.Length
		});
		return new JsonObject
		{
			["count"] = array.Length,
			["windows"] = new JsonArray(array)
		};
	}

	public static JsonObject WindowList(JsonElement args)
	{
		string titleContains = GetString(args, "titleContains", "");
		string processName = GetString(args, "processName", "");
		List<ActiveWindowInfo> list = WindowController.ListWindows(processName, titleContains);
		AuditLog.Write("window.list", new
		{
			processName = processName,
			titleContains = titleContains,
			count = list.Count
		});
		JsonObject obj = new JsonObject { ["count"] = list.Count };
		JsonNode[] array = list.Select((ActiveWindowInfo x) => DesktopState.ActiveWindowJson(x)).ToArray();
		obj["windows"] = new JsonArray((ReadOnlySpan<JsonNode?>)array);
		return obj;
	}

	public static JsonObject WindowFind(JsonElement args)
	{
		WindowTarget target = TargetFromArgs(args);
		ActiveWindowInfo activeWindowInfo = WindowController.Find(target);
		JsonObject jsonObject = new JsonObject
		{
			["found"] = (object)activeWindowInfo != null,
			["target"] = TargetJson(target),
			["window"] = DesktopState.ActiveWindowJson(activeWindowInfo)
		};
		AuditLog.Write("window.find", jsonObject);
		return jsonObject;
	}

	public static JsonObject WindowIsMinimized(JsonElement args)
	{
		ActiveWindowInfo activeWindowInfo = WindowController.RequireWindow(RequireHandle(args));
		bool flag = NativeMethods.IsIconic(activeWindowInfo.Handle);
		JsonObject jsonObject = new JsonObject
		{
			["hwnd"] = ((IntPtr)activeWindowInfo.Handle).ToInt64(),
			["title"] = activeWindowInfo.Title,
			["processName"] = activeWindowInfo.ProcessName,
			["isMinimized"] = flag
		};
		AuditLog.Write("window.is_minimized", jsonObject);
		return jsonObject;
	}

	public static JsonObject WindowRestore(JsonElement args)
	{
		JsonObject jsonObject = WindowController.Restore(RequireHandle(args));
		AuditLog.Write("window.restore", jsonObject);
		return jsonObject;
	}

	public static JsonObject WindowFocus(JsonElement args)
	{
		JsonObject jsonObject = WindowController.Focus(RequireHandle(args), GetInt(args, "waitMs", 2500));
		AuditLog.Write("window.focus", jsonObject);
		return jsonObject;
	}

	public static JsonObject WindowBringToFront(JsonElement args)
	{
		JsonObject jsonObject = WindowController.BringToFront(RequireHandle(args), GetInt(args, "waitMs", 2500));
		AuditLog.Write("window.bring_to_front", jsonObject);
		return jsonObject;
	}

	public static JsonObject WindowMaximize(JsonElement args)
	{
		JsonObject jsonObject = WindowController.Maximize(RequireHandle(args));
		AuditLog.Write("window.maximize", jsonObject);
		return jsonObject;
	}

	public static JsonObject WindowMinimize(JsonElement args)
	{
		JsonObject jsonObject = WindowController.Minimize(RequireHandle(args));
		AuditLog.Write("window.minimize", jsonObject);
		return jsonObject;
	}

	public static JsonObject WindowClose(JsonElement args)
	{
		JsonObject jsonObject = WindowController.Close(RequireHandle(args));
		AuditLog.Write("window.close", jsonObject);
		return jsonObject;
	}

	public static JsonObject WindowEnsureInteractive(JsonElement args)
	{
		WindowEnsureResult windowEnsureResult = WindowController.EnsureInteractive(TargetFromArgs(args), GetInt(args, "waitMs", 5000));
		AuditLog.Write("window.ensure_interactive", windowEnsureResult.Payload);
		return windowEnsureResult.Payload;
	}

	public static JsonObject WindowEnsureVisible(JsonElement args)
	{
		JsonObject jsonObject = WindowController.EnsureInteractive(TargetFromArgs(args), GetInt(args, "waitMs", 5000)).Payload.DeepClone().AsObject();
		jsonObject["status"] = "visible";
		AuditLog.Write("window.ensure_visible", jsonObject);
		return jsonObject;
	}

	public static JsonObject DesktopOpenStartMenu(JsonElement args)
	{
		GuardInputAllowed(args, "desktop.open_start_menu");
		InputController.Hotkey("win");
		Thread.Sleep(Math.Clamp(GetInt(args, "waitMs", 500), 100, 5000));
		ScreenCaptureResult screenCaptureResult = ScreenCapture.Capture(null);
		JsonObject jsonObject = Ok("start_menu_opened", new JsonObject
		{
			["activeWindow"] = DesktopState.ActiveWindowJson(DesktopState.GetActiveWindow()),
			["screenshotPath"] = screenCaptureResult.Path,
			["screenshotSha256"] = screenCaptureResult.Sha256,
			["screenshotBytes"] = screenCaptureResult.Bytes
		});
		AuditLog.Write("desktop.open_start_menu", jsonObject);
		return jsonObject;
	}

	public static JsonObject DesktopSearchWindows(JsonElement args)
	{
		GuardInputAllowed(args, "desktop.search_windows");
		string text = RequireString(args, "query");
		InputController.Hotkey("win+s");
		Thread.Sleep(500);
		ActiveWindowInfo activeWindowInfo = WaitForShellSearchWindow(2000);
		if ((object)activeWindowInfo == null)
		{
			InputController.Hotkey("win");
			Thread.Sleep(500);
			activeWindowInfo = WaitForShellSearchWindow(2000);
		}
		InputController.TypeText(text);
		Thread.Sleep(Math.Clamp(GetInt(args, "waitMs", 800), 100, 8000));
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		ScreenCaptureResult screenCaptureResult = ScreenCapture.Capture(null);
		JsonObject jsonObject = Ok("windows_search_typed", new JsonObject
		{
			["querySha256"] = HashString(text),
			["queryLength"] = text.Length,
			["searchWindow"] = DesktopState.ActiveWindowJson(activeWindowInfo),
			["activeWindow"] = DesktopState.ActiveWindowJson(activeWindow),
			["searchForegroundConfirmed"] = IsShellSearchWindow(activeWindow),
			["screenshotPath"] = screenCaptureResult.Path,
			["screenshotSha256"] = screenCaptureResult.Sha256,
			["screenshotBytes"] = screenCaptureResult.Bytes
		});
		AuditLog.Write("desktop.search_windows", jsonObject);
		return jsonObject;
	}

	public static JsonObject DesktopOpenApp(JsonElement args)
	{
		GuardInputAllowed(args, "desktop.open_app");
		string text = RequireString(args, "name");
		string text2 = GetString(args, "processName", ProcessNameGuess(text));
		string text3 = GetString(args, "titleContains", "");
		int num = Math.Clamp(GetInt(args, "waitMs", 8000), 500, 30000);
		WindowTarget windowTarget = TargetFromArgs(args)with
		{
			Name = text,
			ProcessName = text2,
			TitleContains = text3
		};
		ApplicationResolution applicationResolution = ApplicationResolver.Resolve(windowTarget);
		JsonObject jsonObject = null;
		if (applicationResolution.Resolved)
		{
			jsonObject = WindowController.OpenApp(windowTarget, num);
			if (jsonObject["window"] is JsonObject jsonObject2 && jsonObject2["handle"] != null)
			{
				WindowEnsureResult windowEnsureResult = WindowController.EnsureInteractive(new WindowTarget(jsonObject["window"]["handle"].GetValue<long>(), text2, text3, "", "", ""), num);
				JsonObject jsonObject3 = Ok("desktop_app_opened_direct", new JsonObject
				{
					["querySha256"] = HashString(text),
					["queryLength"] = text.Length,
					["expectedProcess"] = text2,
					["resolution"] = jsonObject.DeepClone(),
					["window"] = DesktopState.ActiveWindowJson(windowEnsureResult.Window),
					["ensureInteractive"] = windowEnsureResult.Payload.DeepClone()
				});
				AuditLog.Write("desktop.open_app", jsonObject3);
				return jsonObject3;
			}
		}
		JsonObject jsonObject4 = DesktopSearchWindows(new JsonObject
		{
			["query"] = text,
			["waitMs"] = 700
		}.Deserialize<JsonElement>());
		InputController.Hotkey("enter");
		DateTime dateTime = DateTime.UtcNow.AddMilliseconds(num);
		ActiveWindowInfo activeWindowInfo = null;
		while (DateTime.UtcNow < dateTime)
		{
			ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
			if ((object)activeWindow != null && ProcessMatches(activeWindow.ProcessName, text2) && (string.IsNullOrWhiteSpace(text3) || activeWindow.Title.Contains(text3, StringComparison.OrdinalIgnoreCase)))
			{
				activeWindowInfo = activeWindow;
				break;
			}
			activeWindowInfo = DesktopState.FindWindow(text2, text3);
			if ((object)activeWindowInfo != null)
			{
				break;
			}
			PopupClassifier.ThrowIfFatalForeground(windowTarget, "desktop_open_app_search_loop");
			Thread.Sleep(150);
		}
		if ((object)activeWindowInfo == null)
		{
			JsonObject jsonObject5 = (applicationResolution.Resolved ? (jsonObject ?? new JsonObject { ["status"] = "direct_open_not_attempted" }) : WindowController.OpenApp(windowTarget, num));
			JsonObject jsonObject6 = new JsonObject
			{
				["status"] = "opened_with_process_fallback",
				["querySha256"] = HashString(text),
				["expectedProcess"] = text2,
				["resolutionFound"] = applicationResolution.Resolved,
				["resolution"] = JsonSerializer.SerializeToNode(applicationResolution, ProgramJson.Options),
				["startSearch"] = jsonObject4.DeepClone(),
				["fallback"] = jsonObject5.DeepClone()
			};
			AuditLog.Write("desktop.open_app", jsonObject6);
			return jsonObject6;
		}
		WindowEnsureResult windowEnsureResult2 = WindowController.EnsureInteractive(new WindowTarget(((IntPtr)activeWindowInfo.Handle).ToInt64(), text2, text3, "", "", ""), num);
		JsonObject jsonObject7 = Ok("desktop_app_opened", new JsonObject
		{
			["querySha256"] = HashString(text),
			["queryLength"] = text.Length,
			["expectedProcess"] = text2,
			["startSearch"] = jsonObject4.DeepClone(),
			["window"] = DesktopState.ActiveWindowJson(windowEnsureResult2.Window),
			["ensureInteractive"] = windowEnsureResult2.Payload.DeepClone()
		});
		AuditLog.Write("desktop.open_app", jsonObject7);
		return jsonObject7;
	}

	public static JsonObject DesktopOpenPath(JsonElement args)
	{
		string text = RequireString(args, "path");
		Process process = Process.Start(new ProcessStartInfo
		{
			FileName = text,
			UseShellExecute = true
		});
		Thread.Sleep(Math.Clamp(GetInt(args, "waitMs", 800), 100, 10000));
		JsonObject jsonObject = Ok("path_opened", new JsonObject
		{
			["path"] = text,
			["processId"] = process?.Id,
			["activeWindow"] = DesktopState.ActiveWindowJson(DesktopState.GetActiveWindow())
		});
		AuditLog.Write("desktop.open_path", jsonObject);
		return jsonObject;
	}

	public static JsonObject DesktopOpenUrl(JsonElement args)
	{
		string text = RequireString(args, "url");
		Process process = Process.Start(new ProcessStartInfo
		{
			FileName = "msedge.exe",
			Arguments = "\"" + text + "\" --force-renderer-accessibility",
			UseShellExecute = true
		});
		Thread.Sleep(Math.Clamp(GetInt(args, "waitMs", 5000), 500, 20000));
		JsonObject jsonObject = Ok("url_opened", new JsonObject
		{
			["url"] = text,
			["processId"] = process?.Id,
			["activeWindow"] = DesktopState.ActiveWindowJson(DesktopState.GetActiveWindow())
		});
		AuditLog.Write("desktop.open_url", jsonObject);
		return jsonObject;
	}

	public static JsonObject ComputerOpenApp(JsonElement args)
	{
		JsonObject jsonObject = WindowController.OpenApp(TargetFromArgs(args), GetInt(args, "waitMs", 5000));
		AuditLog.Write("computer.open_app", jsonObject);
		return jsonObject;
	}

	public static JsonObject ComputerClickTag(JsonElement args)
	{
		int num = GetInt(args, "index", -1);
		(int, int)? tag = TagStore.GetTag(num);
		if (!tag.HasValue)
		{
			throw new McpException(-32602, $"Visual tag index {num} not found. Call visual.observe(som=true) first.");
		}
		AuditLog.Write("computer.click_tag", new
		{
			index = num,
			tag = tag
		});
		return ComputerClick(new JsonObject
		{
			["x"] = tag.Value.Item1,
			["y"] = tag.Value.Item2
		}.Deserialize<JsonElement>());
	}

	public static JsonObject ComputerObserveActiveWindow(JsonElement args)
	{
		WindowEnsureResult windowEnsureResult = WindowController.EnsureInteractive(TargetFromArgs(args), GetInt(args, "waitMs", 5000));
		bool num = GetBool(args, "includeImage", fallback: false);
		bool flag = GetBool(args, "som", fallback: false);
		ScreenCaptureResult screenCaptureResult = (flag ? VisualTagger.CaptureWithTags(windowEnsureResult.Window) : ScreenCapture.Capture(windowEnsureResult.Window));
		JsonObject jsonObject = new JsonObject
		{
			["status"] = "active_window_observed",
			["ensureInteractive"] = windowEnsureResult.Payload.DeepClone(),
			["activeWindow"] = DesktopState.ActiveWindowJson(windowEnsureResult.Window),
			["screenshotPath"] = screenCaptureResult.Path,
			["screenshotSha256"] = screenCaptureResult.Sha256,
			["screenshotBytes"] = screenCaptureResult.Bytes,
			["bounds"] = screenCaptureResult.BoundsJson,
			["somEnabled"] = flag,
			["tagCount"] = (flag ? TagStore.LastCount : 0)
		};
		if (num)
		{
			jsonObject["inlineImageBase64"] = Convert.ToBase64String(File.ReadAllBytes(screenCaptureResult.Path));
		}
		AuditLog.Write("computer.observe", new
		{
			som = flag,
			tagCount = (flag ? TagStore.LastCount : 0),
			activeWindow = windowEnsureResult.Window?.Title
		});
		return jsonObject;
	}

	public static JsonObject ComputerClick(JsonElement args)
	{
		GuardInputAllowed(args, "computer.click");
		WindowTarget windowTarget = TargetFromArgs(args);
		int waitMs = GetInt(args, "waitMs", 5000);
		bool detectHumanInput = GetBool(args, "detectHumanInput", fallback: true);
		AutopilotStateSnapshot expected = StateReconciler.Capture(windowTarget);
		InputAttemptOutcome inputAttemptOutcome = ComputerClickAttempt(args, windowTarget, waitMs, detectHumanInput, 1);
		if (!inputAttemptOutcome.Interrupted)
		{
			AuditLog.Write("computer.click", inputAttemptOutcome.Payload);
			return inputAttemptOutcome.Payload;
		}
		ReconciliationResult reconciliationResult = StateReconciler.YieldAndRecover((!windowTarget.Handle.HasValue && inputAttemptOutcome.WindowHandle.HasValue) ? windowTarget with
		{
			Handle = inputAttemptOutcome.WindowHandle
		} : windowTarget, inputAttemptOutcome.WindowHandle, waitMs, expected);
		WindowEnsureResult recovery = reconciliationResult.Recovery;
		WindowTarget target = ((!windowTarget.Handle.HasValue) ? windowTarget with
		{
			Handle = ((IntPtr)recovery.Window.Handle).ToInt64()
		} : windowTarget);
		InputAttemptOutcome inputAttemptOutcome2 = ComputerClickAttempt(args, target, waitMs, detectHumanInput, 2);
		string status = (inputAttemptOutcome2.Interrupted ? "interrupted_by_human_input_unrecovered" : "recovered_after_human_interruption");
		JsonObject obj = new JsonObject
		{
			["recoveryAttempted"] = true,
			["recovery"] = recovery.Payload.DeepClone(),
			["stateReconciliation"] = reconciliationResult.Payload.DeepClone(),
			["humanInterruptionDetected"] = inputAttemptOutcome.HumanInterruptionDetected || inputAttemptOutcome2.HumanInterruptionDetected,
			["windowInterruptionDetected"] = inputAttemptOutcome.WindowInterruptionDetected || inputAttemptOutcome2.WindowInterruptionDetected
		};
		InlineArray2<JsonNode> buffer = default(InlineArray2<JsonNode>);
		buffer[0] = inputAttemptOutcome.Payload.DeepClone();
		buffer[1] = inputAttemptOutcome2.Payload.DeepClone();
		obj["attempts"] = new JsonArray(buffer);
		JsonObject jsonObject = Ok(status, obj);
		AuditLog.Write("computer.click", jsonObject);
		return jsonObject;
	}

	public static JsonObject ComputerDoubleClick(JsonElement args)
	{
		JsonObject jsonObject = JsonNode.Parse(args.GetRawText()).AsObject();
		jsonObject["clicks"] = 2;
		JsonObject jsonObject2 = ComputerClick(jsonObject.Deserialize<JsonElement>());
		AuditLog.Write("computer.double_click", jsonObject2);
		return jsonObject2;
	}

	public static JsonObject ComputerType(JsonElement args)
	{
		GuardInputAllowed(args, "computer.type");
		WindowTarget windowTarget = TargetFromArgs(args);
		string text = RequireString(args, "text");
		int waitMs = GetInt(args, "waitMs", 5000);
		bool detectHumanInput = GetBool(args, "detectHumanInput", fallback: true);
		int charDelayMs = Math.Clamp(GetInt(args, "charDelayMs", 8), 0, 1000);
		AutopilotStateSnapshot expected = StateReconciler.Capture(windowTarget);
		InputAttemptOutcome inputAttemptOutcome = ComputerTypeAttempt(windowTarget, text, 0, waitMs, detectHumanInput, 1, charDelayMs);
		if (!inputAttemptOutcome.Interrupted)
		{
			AuditLog.Write("computer.type", inputAttemptOutcome.Payload);
			return inputAttemptOutcome.Payload;
		}
		ReconciliationResult reconciliationResult = StateReconciler.YieldAndRecover((!windowTarget.Handle.HasValue && inputAttemptOutcome.WindowHandle.HasValue) ? windowTarget with
		{
			Handle = inputAttemptOutcome.WindowHandle
		} : windowTarget, inputAttemptOutcome.WindowHandle, waitMs, expected);
		WindowEnsureResult recovery = reconciliationResult.Recovery;
		WindowTarget target = ((!windowTarget.Handle.HasValue) ? windowTarget with
		{
			Handle = ((IntPtr)recovery.Window.Handle).ToInt64()
		} : windowTarget);
		int num = Math.Clamp(inputAttemptOutcome.TypedChars, 0, text.Length);
		InputAttemptOutcome inputAttemptOutcome2 = ComputerTypeAttempt(target, text, num, waitMs, detectHumanInput, 2, charDelayMs);
		int num2 = inputAttemptOutcome.TypedChars + inputAttemptOutcome2.TypedChars;
		string status = (inputAttemptOutcome2.Interrupted ? "interrupted_by_human_input_unrecovered" : "recovered_after_human_interruption");
		JsonObject obj = new JsonObject
		{
			["textLength"] = text.Length,
			["textSha256"] = HashString(text),
			["typedChars"] = num2,
			["completed"] = !inputAttemptOutcome2.Interrupted && num2 == text.Length,
			["retryStartIndex"] = num,
			["recoveryAttempted"] = true,
			["recovery"] = recovery.Payload.DeepClone(),
			["stateReconciliation"] = reconciliationResult.Payload.DeepClone(),
			["humanInterruptionDetected"] = inputAttemptOutcome.HumanInterruptionDetected || inputAttemptOutcome2.HumanInterruptionDetected,
			["windowInterruptionDetected"] = inputAttemptOutcome.WindowInterruptionDetected || inputAttemptOutcome2.WindowInterruptionDetected
		};
		InlineArray2<JsonNode> buffer = default(InlineArray2<JsonNode>);
		buffer[0] = inputAttemptOutcome.Payload.DeepClone();
		buffer[1] = inputAttemptOutcome2.Payload.DeepClone();
		obj["attempts"] = new JsonArray(buffer);
		JsonObject jsonObject = Ok(status, obj);
		AuditLog.Write("computer.type", jsonObject);
		return jsonObject;
	}

	public static JsonObject ComputerHotkey(JsonElement args)
	{
		GuardInputAllowed(args, "computer.hotkey");
		WindowTarget windowTarget = TargetFromArgs(args);
		int waitMs = GetInt(args, "waitMs", 5000);
		bool detectHumanInput = GetBool(args, "detectHumanInput", fallback: true);
		AutopilotStateSnapshot expected = StateReconciler.Capture(windowTarget);
		InputAttemptOutcome inputAttemptOutcome = ComputerHotkeyAttempt(args, windowTarget, waitMs, detectHumanInput, 1);
		if (!inputAttemptOutcome.Interrupted)
		{
			AuditLog.Write("computer.hotkey", inputAttemptOutcome.Payload);
			return inputAttemptOutcome.Payload;
		}
		ReconciliationResult reconciliationResult = StateReconciler.YieldAndRecover((!windowTarget.Handle.HasValue && inputAttemptOutcome.WindowHandle.HasValue) ? windowTarget with
		{
			Handle = inputAttemptOutcome.WindowHandle
		} : windowTarget, inputAttemptOutcome.WindowHandle, waitMs, expected);
		WindowEnsureResult recovery = reconciliationResult.Recovery;
		WindowTarget target = ((!windowTarget.Handle.HasValue) ? windowTarget with
		{
			Handle = ((IntPtr)recovery.Window.Handle).ToInt64()
		} : windowTarget);
		InputAttemptOutcome inputAttemptOutcome2 = ComputerHotkeyAttempt(args, target, waitMs, detectHumanInput, 2);
		string status = (inputAttemptOutcome2.Interrupted ? "interrupted_by_human_input_unrecovered" : "recovered_after_human_interruption");
		JsonObject obj = new JsonObject
		{
			["recoveryAttempted"] = true,
			["recovery"] = recovery.Payload.DeepClone(),
			["stateReconciliation"] = reconciliationResult.Payload.DeepClone(),
			["humanInterruptionDetected"] = inputAttemptOutcome.HumanInterruptionDetected || inputAttemptOutcome2.HumanInterruptionDetected,
			["windowInterruptionDetected"] = inputAttemptOutcome.WindowInterruptionDetected || inputAttemptOutcome2.WindowInterruptionDetected
		};
		InlineArray2<JsonNode> buffer = default(InlineArray2<JsonNode>);
		buffer[0] = inputAttemptOutcome.Payload.DeepClone();
		buffer[1] = inputAttemptOutcome2.Payload.DeepClone();
		obj["attempts"] = new JsonArray(buffer);
		JsonObject jsonObject = Ok(status, obj);
		AuditLog.Write("computer.hotkey", jsonObject);
		return jsonObject;
	}

	public static JsonObject ComputerPress(JsonElement args)
	{
		string text = RequireString(args, "key");
		JsonObject jsonObject = JsonNode.Parse(args.GetRawText()).AsObject();
		jsonObject.Remove("key");
		jsonObject["keys"] = text;
		JsonObject jsonObject2 = ComputerHotkey(jsonObject.Deserialize<JsonElement>());
		AuditLog.Write("computer.press", jsonObject2);
		return jsonObject2;
	}

	public static JsonObject ComputerScroll(JsonElement args)
	{
		GuardInputAllowed(args, "computer.scroll");
		WindowEnsureResult windowEnsureResult = WindowController.EnsureInteractive(TargetFromArgs(args), GetInt(args, "waitMs", 5000));
		int num = GetInt(args, "delta", GetInt(args, "amount", 0));
		bool targeted = GetBool(args, "targeted", true);
		if (targeted && windowEnsureResult.Window?.Handle != null && windowEnsureResult.Window.Handle != IntPtr.Zero)
		{
			InputController.TargetedScroll(num, windowEnsureResult.Window.Handle);
		}
		else
		{
			InputController.Scroll(num);
		}
		JsonObject jsonObject = Ok("scrolled", new JsonObject
		{
			["delta"] = num,
			["targeted"] = targeted,
			["targetWindow"] = DesktopState.ActiveWindowJson(windowEnsureResult.Window),
			["foregroundConfirmed"] = DesktopState.GetActiveWindow()?.Handle == windowEnsureResult.Window.Handle
		});
		AuditLog.Write("computer.scroll", jsonObject);
		return jsonObject;
	}

	public static JsonObject ComputerDrag(JsonElement args)
	{
		GuardInputAllowed(args, "computer.drag");
		WindowEnsureResult windowEnsureResult = WindowController.EnsureInteractive(TargetFromArgs(args), GetInt(args, "waitMs", 5000));
		int num = RequireInt(args, "x1");
		int num2 = RequireInt(args, "y1");
		int num3 = RequireInt(args, "x2");
		int num4 = RequireInt(args, "y2");
		InputController.Drag(num, num2, num3, num4, Math.Clamp(GetInt(args, "steps", 12), 2, 80));
		JsonObject jsonObject = Ok("dragged", new JsonObject
		{
			["x1"] = num,
			["y1"] = num2,
			["x2"] = num3,
			["y2"] = num4,
			["targetWindow"] = DesktopState.ActiveWindowJson(windowEnsureResult.Window),
			["foregroundConfirmed"] = DesktopState.GetActiveWindow()?.Handle == windowEnsureResult.Window.Handle
		});
		AuditLog.Write("computer.drag", jsonObject);
		return jsonObject;
	}

	private static InputAttemptOutcome ComputerClickAttempt(JsonElement args, WindowTarget target, int waitMs, bool detectHumanInput, int attempt)
	{
		int num = RequireInt(args, "x");
		int num2 = RequireInt(args, "y");
		string text = GetString(args, "button", "left").ToLowerInvariant();
		int num3 = Math.Clamp(GetInt(args, "clicks", 1), 1, 3);
		string text2 = GetString(args, "clickBackend", "sendinput_absolute");
		WindowEnsureResult windowEnsureResult = WindowController.EnsureInteractive(target, waitMs);
		using HumanInputMonitor humanInputMonitor = HumanInputMonitor.Start(detectHumanInput);
		bool humanInputDetected = humanInputMonitor.HumanInputDetected;
		JsonObject jsonObject = null;
		long? targetHwndRaw = GetLongOrNull(args, "targetHwnd");
		nint? targetHwnd = targetHwndRaw.HasValue ? new IntPtr((long)targetHwndRaw.Value) : null;
		if (!humanInputDetected)
		{
			jsonObject = InputController.Click(num, num2, text, num3, text2, targetHwnd);
			Thread.Sleep(120);
		}
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		bool flag = !targetHwnd.HasValue && (activeWindow?.Handle != windowEnsureResult.Window.Handle || NativeMethods.IsIconic(windowEnsureResult.Window.Handle));
		bool flag2 = humanInputMonitor.HumanInputDetected || flag;
		return new InputAttemptOutcome(Ok(flag2 ? "interrupted_by_human_input" : "clicked", new JsonObject
		{
			["attempt"] = attempt,
			["x"] = num,
			["y"] = num2,
			["button"] = text,
			["clicks"] = num3,
			["clickBackend"] = text2,
			["clickDetail"] = jsonObject?.DeepClone(),
			["completed"] = !flag2,
			["interruptedBeforeAction"] = humanInputDetected,
			["interruptionDetected"] = flag2,
			["humanInterruptionDetected"] = humanInputMonitor.HumanInputDetected,
			["windowInterruptionDetected"] = flag,
			["humanInputKind"] = humanInputMonitor.LastKind,
			["humanInputCount"] = humanInputMonitor.HumanInputCount,
			["firstHumanInputUtc"] = humanInputMonitor.FirstHumanInputUtc,
			["lastHumanInputUtc"] = humanInputMonitor.LastHumanInputUtc,
			["targetWindow"] = DesktopState.ActiveWindowJson(windowEnsureResult.Window),
			["activeWindow"] = DesktopState.ActiveWindowJson(activeWindow),
			["foregroundConfirmed"] = activeWindow?.Handle == windowEnsureResult.Window.Handle
		}), flag2, humanInputMonitor.HumanInputDetected, flag, ((IntPtr)windowEnsureResult.Window.Handle).ToInt64(), 0);
	}

	private static InputAttemptOutcome ComputerHotkeyAttempt(JsonElement args, WindowTarget target, int waitMs, bool detectHumanInput, int attempt)
	{
		string text = RequireString(args, "keys");
		WindowEnsureResult windowEnsureResult = WindowController.EnsureInteractive(target, waitMs);
		using HumanInputMonitor humanInputMonitor = HumanInputMonitor.Start(detectHumanInput);
		bool humanInputDetected = humanInputMonitor.HumanInputDetected;
		if (!humanInputDetected)
		{
			InputController.Hotkey(text);
			Thread.Sleep(160);
		}
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		bool flag = activeWindow?.Handle != windowEnsureResult.Window.Handle || NativeMethods.IsIconic(windowEnsureResult.Window.Handle);
		bool flag2 = humanInputMonitor.HumanInputDetected || flag;
		return new InputAttemptOutcome(Ok(flag2 ? "interrupted_by_human_input" : "hotkey_sent", new JsonObject
		{
			["attempt"] = attempt,
			["keys"] = text,
			["completed"] = !flag2,
			["interruptedBeforeAction"] = humanInputDetected,
			["interruptionDetected"] = flag2,
			["humanInterruptionDetected"] = humanInputMonitor.HumanInputDetected,
			["windowInterruptionDetected"] = flag,
			["humanInputKind"] = humanInputMonitor.LastKind,
			["humanInputCount"] = humanInputMonitor.HumanInputCount,
			["firstHumanInputUtc"] = humanInputMonitor.FirstHumanInputUtc,
			["lastHumanInputUtc"] = humanInputMonitor.LastHumanInputUtc,
			["targetWindow"] = DesktopState.ActiveWindowJson(windowEnsureResult.Window),
			["activeWindow"] = DesktopState.ActiveWindowJson(activeWindow),
			["foregroundConfirmed"] = activeWindow?.Handle == windowEnsureResult.Window.Handle
		}), flag2, humanInputMonitor.HumanInputDetected, flag, ((IntPtr)windowEnsureResult.Window.Handle).ToInt64(), 0);
	}

	private static InputAttemptOutcome ComputerTypeAttempt(WindowTarget target, string text, int startIndex, int waitMs, bool detectHumanInput, int attempt, int charDelayMs)
	{
		WindowEnsureResult windowEnsureResult = WindowController.EnsureInteractive(target, waitMs);
		if (startIndex == 0)
		{
			NativeMethods.Rect rect = windowEnsureResult.Window.Rect;
			InputController.Click(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2, "left", 1);
			Thread.Sleep(200);
		}
		WindowController.InputFocusAttempt inputFocusAttempt = WindowController.PrepareTextInput(windowEnsureResult.Window.Handle);
		int num = 0;
		bool flag = false;
		string text2 = "";
		using HumanInputMonitor humanInputMonitor = HumanInputMonitor.Start(detectHumanInput);
		for (int i = startIndex; i < text.Length; i++)
		{
			if (humanInputMonitor.HumanInputDetected)
			{
				break;
			}
			if (NativeMethods.IsIconic(windowEnsureResult.Window.Handle))
			{
				flag = true;
				text2 = "target_minimized";
				break;
			}
			if (NativeMethods.GetForegroundWindow() != windowEnsureResult.Window.Handle)
			{
				flag = true;
				text2 = "foreground_lost";
				break;
			}
			InputController.TypeText(text[i].ToString(), windowEnsureResult.Window.Handle);
			num++;
			if (charDelayMs > 0)
			{
				Thread.Sleep(charDelayMs);
			}
		}
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		bool flag2 = humanInputMonitor.HumanInputDetected || flag;
		bool flag3 = startIndex + num == text.Length && !flag2;
		JsonObject jsonObject = new JsonObject
		{
			["attempted"] = inputFocusAttempt.Attempted,
			["focused"] = inputFocusAttempt.Focused,
			["controlType"] = inputFocusAttempt.ControlType,
			["name"] = inputFocusAttempt.Name,
			["method"] = inputFocusAttempt.Method
		};
		if (inputFocusAttempt.ClickX.HasValue && inputFocusAttempt.ClickY.HasValue)
		{
			jsonObject["clickX"] = inputFocusAttempt.ClickX.Value;
			jsonObject["clickY"] = inputFocusAttempt.ClickY.Value;
		}
		return new InputAttemptOutcome(Ok(flag2 ? "interrupted_by_human_input" : "typed", new JsonObject
		{
			["attempt"] = attempt,
			["charDelayMs"] = charDelayMs,
			["startIndex"] = startIndex,
			["textLength"] = text.Length,
			["textSha256"] = HashString(text),
			["typedChars"] = num,
			["completed"] = flag3,
			["interruptionDetected"] = flag2,
			["humanInterruptionDetected"] = humanInputMonitor.HumanInputDetected,
			["windowInterruptionDetected"] = flag,
			["windowInterruptionReason"] = text2,
			["humanInputKind"] = humanInputMonitor.LastKind,
			["humanInputCount"] = humanInputMonitor.HumanInputCount,
			["firstHumanInputUtc"] = humanInputMonitor.FirstHumanInputUtc,
			["lastHumanInputUtc"] = humanInputMonitor.LastHumanInputUtc,
			["targetWindow"] = DesktopState.ActiveWindowJson(windowEnsureResult.Window),
			["activeWindow"] = DesktopState.ActiveWindowJson(activeWindow),
			["foregroundConfirmed"] = activeWindow?.Handle == windowEnsureResult.Window.Handle,
			["inputFocus"] = jsonObject
		}), flag2, humanInputMonitor.HumanInputDetected, flag, ((IntPtr)windowEnsureResult.Window.Handle).ToInt64(), num);
	}

	public static JsonObject InputBeginTransaction(JsonElement args)
	{
		string text = GetString(args, "transactionId", Guid.NewGuid().ToString("N"));
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		JsonObject jsonObject = Ok("transaction_started", new JsonObject
		{
			["transactionId"] = text,
			["activeWindow"] = DesktopState.ActiveWindowJson(activeWindow),
			["startedUtc"] = DateTime.UtcNow.ToString("o")
		});
		AuditLog.Write("input.begin_transaction", jsonObject);
		return jsonObject;
	}

	public static JsonObject InputDetectHumanInterruption(JsonElement args)
	{
		int num = Math.Clamp(GetInt(args, "durationMs", 250), 0, 10000);
		using HumanInputMonitor humanInputMonitor = HumanInputMonitor.Start(enabled: true);
		if (num > 0)
		{
			Thread.Sleep(num);
		}
		JsonObject jsonObject = Ok(humanInputMonitor.HumanInputDetected ? "human_interruption_detected" : "no_human_interruption", new JsonObject
		{
			["durationMs"] = num,
			["humanInterruptionDetected"] = humanInputMonitor.HumanInputDetected,
			["humanInputKind"] = humanInputMonitor.LastKind,
			["humanInputCount"] = humanInputMonitor.HumanInputCount,
			["firstHumanInputUtc"] = humanInputMonitor.FirstHumanInputUtc,
			["lastHumanInputUtc"] = humanInputMonitor.LastHumanInputUtc,
			["activeWindow"] = DesktopState.ActiveWindowJson(DesktopState.GetActiveWindow())
		});
		AuditLog.Write("input.detect_human_interruption", jsonObject);
		return jsonObject;
	}

	public static JsonObject InputAbortOnHumanInput(JsonElement args)
	{
		JsonObject jsonObject = InputDetectHumanInterruption(args);
		bool flag = jsonObject["humanInterruptionDetected"]?.GetValue<bool>() ?? false;
		JsonObject jsonObject2 = Ok(flag ? "abort_current_burst" : "continue_current_burst", new JsonObject
		{
			["abort"] = flag,
			["detection"] = jsonObject.DeepClone()
		});
		AuditLog.Write("input.abort_on_human_input", jsonObject2);
		return jsonObject2;
	}

	public static JsonObject InputRecoverFocus(JsonElement args)
	{
		WindowEnsureResult windowEnsureResult = WindowController.EnsureInteractive(TargetFromArgs(args), GetInt(args, "waitMs", 5000));
		JsonObject jsonObject = Ok("focus_recovered", new JsonObject
		{
			["recovery"] = windowEnsureResult.Payload.DeepClone(),
			["activeWindow"] = DesktopState.ActiveWindowJson(DesktopState.GetActiveWindow())
		});
		AuditLog.Write("input.recover_focus", jsonObject);
		return jsonObject;
	}

	public static async Task<JsonObject> InputRetryAfterInterruptionAsync(JsonElement args)
	{
		JsonObject recovery = null;
		if (HasTarget(args))
		{
			recovery = WindowController.EnsureInteractive(TargetFromArgs(args), GetInt(args, "waitMs", 5000)).Payload;
		}
		JsonObject jsonObject;
		if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("actions", out var value) && value.ValueKind == JsonValueKind.Array)
		{
			jsonObject = await ComputerActionBatchAsync(args);
		}
		else
		{
			if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("action", out var value2) || value2.ValueKind != JsonValueKind.Object)
			{
				throw new McpException(-32602, "input.retry_after_interruption requires action or actions.");
			}
			if (recovery == null && HasTarget(value2))
			{
				recovery = WindowController.EnsureInteractive(TargetFromArgs(value2), GetInt(value2, "waitMs", 5000)).Payload;
			}
			jsonObject = await ComputerActionBatchAsync(new JsonObject { ["actions"] = new JsonArray(JsonNode.Parse(value2.GetRawText())) }.Deserialize<JsonElement>());
		}
		JsonObject jsonObject2 = Ok((jsonObject["status"]?.GetValue<string>() ?? "").Equals("interrupted_by_human_input_unrecovered", StringComparison.OrdinalIgnoreCase) ? "interrupted_by_human_input_unrecovered" : "retry_after_interruption_completed", new JsonObject
		{
			["recoveryAttempted"] = recovery != null,
			["recovery"] = recovery?.DeepClone(),
			["retry"] = jsonObject.DeepClone()
		});
		AuditLog.Write("input.retry_after_interruption", jsonObject2);
		return jsonObject2;
	}

	public static JsonObject InputEndTransaction(JsonElement args)
	{
		string text = GetString(args, "transactionId", "");
		JsonObject jsonObject = Ok(GetString(args, "status", "transaction_ended"), new JsonObject
		{
			["transactionId"] = text,
			["endedUtc"] = DateTime.UtcNow.ToString("o"),
			["activeWindow"] = DesktopState.ActiveWindowJson(DesktopState.GetActiveWindow())
		});
		AuditLog.Write("input.end_transaction", jsonObject);
		return jsonObject;
	}

	public static JsonObject AutonomyStartSession(JsonElement args)
	{
		return AutonomyController.StartSession(args);
	}

	public static JsonObject AutonomyStopSession()
	{
		return AutonomyController.StopSession();
	}

	public static JsonObject AutonomyStatus()
	{
		return AutonomyController.Status();
	}

	public static Task<JsonObject> AutonomyPreflightActionAsync(JsonElement args)
	{
		return AutonomyController.PreflightActionAsync(args);
	}

	public static Task<JsonObject> AutonomyClickElementAsync(JsonElement args)
	{
		return AutonomyController.ClickElementAsync(args);
	}

	public static Task<JsonObject> PopupScanAsync(JsonElement args)
	{
		return PopupInteractionEngine.ScanAsync(args);
	}

	public static Task<JsonObject> PopupInteractAsync(JsonElement args)
	{
		return PopupInteractionEngine.InteractAsync(args);
	}

	public static Task<JsonObject> PopupAutoInteractAsync(JsonElement args)
	{
		return PopupInteractionEngine.AutoInteractAsync(args, "popup.auto_interact");
	}

	public static async Task<JsonObject> ComputerActionBatchAsync(JsonElement args)
	{
		if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("actions", out var value) || value.ValueKind != JsonValueKind.Array)
		{
			throw new McpException(-32602, "computer.action_batch requires an actions array.");
		}
		JsonArray results = new JsonArray();
		int index = 0;
		bool recoveredAfterInterruption = false;
		bool unrecoveredInterruption = false;
		foreach (JsonElement item in value.EnumerateArray())
		{
			if (item.ValueKind != JsonValueKind.Object)
			{
				throw new McpException(-32602, $"Action at index {index} must be an object.");
			}
			string type = GetString(item, "type", "").ToLowerInvariant();
			JsonObject jsonObject;
			switch (type)
			{
			case "open_start_menu":
			case "desktop.open_start_menu":
				jsonObject = DesktopOpenStartMenu(item);
				break;
			case "search_windows":
			case "desktop.search_windows":
				jsonObject = DesktopSearchWindows(item);
				break;
			case "desktop.open_app":
				jsonObject = DesktopOpenApp(item);
				break;
			case "desktop.open_path":
			case "open_path":
				jsonObject = DesktopOpenPath(item);
				break;
			case "desktop.open_url":
			case "open_url":
				jsonObject = DesktopOpenUrl(item);
				break;
			case "computer.open_app":
			case "open_app":
				jsonObject = ComputerOpenApp(item);
				break;
			case "ensure_interactive":
			case "window.ensure_interactive":
				jsonObject = WindowEnsureInteractive(item);
				break;
			case "ensure_visible":
			case "window.ensure_visible":
				jsonObject = WindowEnsureVisible(item);
				break;
			case "window.restore":
			case "restore":
				jsonObject = WindowRestore(item);
				break;
			case "focus":
			case "window.focus":
				jsonObject = WindowFocus(item);
				break;
			case "bring_to_front":
			case "window.bring_to_front":
				jsonObject = WindowBringToFront(item);
				break;
			case "window.maximize":
			case "maximize":
				jsonObject = WindowMaximize(item);
				break;
			case "window.minimize":
			case "minimize":
				jsonObject = WindowMinimize(item);
				break;
			case "computer.click":
			case "click":
				jsonObject = ComputerClick(item);
				break;
			case "computer.double_click":
			case "double_click":
				jsonObject = ComputerDoubleClick(item);
				break;
			case "type":
			case "computer.type":
				jsonObject = ComputerType(item);
				break;
			case "computer.hotkey":
			case "hotkey":
				jsonObject = ComputerHotkey(item);
				break;
			case "computer.press":
			case "press":
				jsonObject = ComputerPress(item);
				break;
			case "computer.scroll":
			case "scroll":
				jsonObject = ComputerScroll(item);
				break;
			case "drag":
			case "computer.drag":
				jsonObject = ComputerDrag(item);
				break;
			case "observe":
			case "computer.observe_active_window":
				jsonObject = ComputerObserveActiveWindow(item);
				break;
			case "visual.observe":
				jsonObject = VisualObserve(item);
				break;
			case "visual.find_text":
				jsonObject = await VisualFindTextAsync(item);
				break;
			case "visual.click_text":
				jsonObject = await VisualClickTextAsync(item);
				break;
			case "visual.detect_modal":
				jsonObject = VisualDetectModal(item);
				break;
			case "popup.scan":
				jsonObject = await PopupScanAsync(item);
				break;
			case "popup.interact":
				jsonObject = await PopupInteractAsync(item);
				break;
			case "popup.auto_interact":
				jsonObject = await PopupAutoInteractAsync(item);
				break;
			case "uia.click":
			case "click_element":
				jsonObject = UiaClick(item);
				break;
			case "wait":
				jsonObject = WaitAction(item);
				break;
			default:
				throw new McpException(-32602, $"Unsupported computer.action_batch type at index {index}: {type}");
			}
			JsonObject jsonObject2 = jsonObject;
			results.Add(new JsonObject
			{
				["index"] = index,
				["type"] = type,
				["result"] = jsonObject2
			});
			string text = jsonObject2["status"]?.GetValue<string>() ?? "";
			if (text.Equals("recovered_after_human_interruption", StringComparison.OrdinalIgnoreCase))
			{
				recoveredAfterInterruption = true;
			}
			else if (text.Equals("interrupted_by_human_input_unrecovered", StringComparison.OrdinalIgnoreCase))
			{
				unrecoveredInterruption = true;
				index++;
				break;
			}
			if (type.Contains("observe", StringComparison.OrdinalIgnoreCase))
			{
				await Task.Yield();
			}
			index++;
		}
		string text2 = (unrecoveredInterruption ? "interrupted_by_human_input_unrecovered" : (recoveredAfterInterruption ? "recovered_after_human_interruption" : "batch_completed"));
		JsonObject result = new JsonObject
		{
			["status"] = text2,
			["count"] = index,
			["recoveredAfterInterruption"] = recoveredAfterInterruption,
			["unrecoveredInterruption"] = unrecoveredInterruption,
			["results"] = results
		};
		AuditLog.Write("computer.action_batch", new
		{
			status = text2,
			count = index,
			recoveredAfterInterruption = recoveredAfterInterruption,
			unrecoveredInterruption = unrecoveredInterruption
		});
		return result;
	}

	public static async Task<JsonObject> CdpStartBrowserAsync(JsonElement args)
	{
		string browser = GetString(args, "browser", "edge");
		int port = GetInt(args, "port", 9222);
		string url = GetString(args, "url", "about:blank");
		bool enableNativePrompts = GetBool(args, "enableNativePrompts", fallback: false);
		bool forceAccessibility = GetBool(args, "forceAccessibility", fallback: true);
		string[] stringArray = GetStringArray(args, "extraArgs", Array.Empty<string>());
		JsonObject jsonObject = await CdpBridge.StartBrowserAsync(browser, port, url, enableNativePrompts, forceAccessibility, stringArray);
		AuditLog.Write("cdp_start_browser", jsonObject);
		return jsonObject;
	}

	public static async Task<JsonObject> CdpListTargetsAsync(JsonElement args)
	{
		int port = GetInt(args, "port", 9222);
		JsonObject jsonObject = await CdpBridge.ListTargetsAsync(port);
		AuditLog.Write("cdp_list_targets", new
		{
			port = port,
			count = (jsonObject["count"]?.GetValue<int>() ?? 0)
		});
		return jsonObject;
	}

	public static async Task<JsonObject> CdpNavigateAsync(JsonElement args)
	{
		int port = GetInt(args, "port", 9222);
		string targetId = GetString(args, "targetId", "");
		string url = RequireString(args, "url");
		JsonObject jsonObject = await CdpBridge.NavigateAsync(port, targetId, url);
		AuditLog.Write("cdp_navigate", new
		{
			port = port,
			targetId = targetId,
			url = url,
			status = jsonObject["status"]?.GetValue<string>()
		});
		return jsonObject;
	}

	public static async Task<JsonObject> CdpEvalAsync(JsonElement args)
	{
		int port = GetInt(args, "port", 9222);
		string targetId = GetString(args, "targetId", "");
		string targetUrlContains = GetString(args, "targetUrlContains", "");
		string targetTitleContains = GetString(args, "targetTitleContains", "");
		string expression = RequireString(args, "expression");
		JsonObject result = await CdpBridge.EvaluateAsync(port, targetId, expression, targetUrlContains, targetTitleContains);
		AuditLog.Write("cdp_eval", new
		{
			port = port,
			targetId = targetId,
			expressionSha256 = HashString(expression)
		});
		return result;
	}

	public static async Task<JsonObject> CdpScreenshotAsync(JsonElement args)
	{
		int port = GetInt(args, "port", 9222);
		string targetId = GetString(args, "targetId", "");
		string targetUrlContains = GetString(args, "targetUrlContains", "");
		string targetTitleContains = GetString(args, "targetTitleContains", "");
		bool fullPage = GetBool(args, "fullPage", fallback: false);
		JsonObject jsonObject = await CdpBridge.ScreenshotAsync(port, targetId, fullPage, targetUrlContains, targetTitleContains);
		AuditLog.Write("cdp_screenshot", new
		{
			port = port,
			targetId = targetId,
			fullPage = fullPage,
			path = jsonObject["path"]?.GetValue<string>()
		});
		return jsonObject;
	}

	public static async Task<JsonObject> BrowserClickSelectorAsync(JsonElement args)
	{
		AutonomyController.RequireActiveSession();
		await PopupInteractionEngine.AutoInteractBeforeActionAsync(args, "browser.click_selector");
		AutonomyController.AuthorizeInput("browser.click_selector", ResolveDeclaredActionWindow(args));
		int port = Math.Clamp(GetInt(args, "port", 9222), 1, 65535);
		string targetId = GetString(args, "targetId", "");
		string targetUrlContains = GetString(args, "targetUrlContains", "");
		string targetTitleContains = GetString(args, "targetTitleContains", "");
		string selector = RequireString(args, "selector");
		int waitAfterMs = Math.Clamp(GetInt(args, "waitAfterMs", 250), 0, 5000);
		JsonObject jsonObject = await CdpBridge.ClickSelectorAsync(port, targetId, targetUrlContains, targetTitleContains, selector, waitAfterMs);
		AutonomyController.RegisterActionResult(jsonObject);
		AuditLog.Write("browser.click_selector", jsonObject);
		return jsonObject;
	}

	public static async Task<JsonObject> BrowserTypeSelectorAsync(JsonElement args)
	{
		AutonomyController.RequireActiveSession();
		await PopupInteractionEngine.AutoInteractBeforeActionAsync(args, "browser.type_selector");
		AutonomyController.AuthorizeInput("browser.type_selector", ResolveDeclaredActionWindow(args));
		int port = Math.Clamp(GetInt(args, "port", 9222), 1, 65535);
		string targetId = GetString(args, "targetId", "");
		string targetUrlContains = GetString(args, "targetUrlContains", "");
		string targetTitleContains = GetString(args, "targetTitleContains", "");
		string selector = RequireString(args, "selector");
		string text = RequireString(args, "text");
		int waitAfterMs = Math.Clamp(GetInt(args, "waitAfterMs", 250), 0, 5000);
		JsonObject jsonObject = await CdpBridge.TypeSelectorAsync(port, targetId, targetUrlContains, targetTitleContains, selector, text, waitAfterMs);
		AutonomyController.RegisterActionResult(jsonObject);
		AuditLog.Write("browser.type_selector", new
		{
			status = jsonObject["status"]?.GetValue<string>(),
			selector = selector,
			textLength = text.Length,
			textSha256 = HashString(text)
		});
		return jsonObject;
	}

	private static ActiveWindowInfo? ResolveDeclaredActionWindow(JsonElement args)
	{
		int processId = GetInt(args, "processId", 0);
		string text = GetString(args, "processName", "").Trim();
		string text2 = (text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(text) : text);
		string text3 = GetString(args, "titleContains", "");
		if (string.IsNullOrWhiteSpace(text3))
		{
			text3 = GetString(args, "targetTitleContains", "");
		}
		if (processId > 0 || !string.IsNullOrWhiteSpace(text2) || !string.IsNullOrWhiteSpace(text3))
		{
			List<ActiveWindowInfo> list = (from w in DesktopState.ListTopLevelWindows(text2, text3)
				where processId <= 0 || w.ProcessId == processId
				where w.Rect.Width > 20 && w.Rect.Height > 20
				orderby w.Handle == NativeMethods.GetForegroundWindow() descending, w.Title.Contains("WCB", StringComparison.OrdinalIgnoreCase) descending
				select w).ToList();
			if (list.Count > 0)
			{
				return list[0];
			}
		}
		return DesktopState.GetActiveWindow();
	}

	public static async Task<JsonObject> BrowserQaScanAsync(JsonElement args)
	{
		int port = Math.Clamp(GetInt(args, "port", 9222), 1, 65535);
		string targetId = GetString(args, "targetId", "");
		string targetUrlContains = GetString(args, "targetUrlContains", "");
		string targetTitleContains = GetString(args, "targetTitleContains", "");
		bool fullPage = GetBool(args, "fullPage", fallback: false);
		JsonObject jsonObject = await CdpBridge.QaScanAsync(port, targetId, targetUrlContains, targetTitleContains, fullPage);
		AuditLog.Write("browser.qa_scan", new
		{
			screenshot = jsonObject["screenshot"]?["path"]?.GetValue<string>(),
			issueCount = (jsonObject["issueCount"]?.GetValue<int>() ?? 0)
		});
		return jsonObject;
	}

	public static async Task<JsonObject> OcrScreenAsync(JsonElement args)
	{
		bool activeWindowOnly = GetBool(args, "activeWindowOnly", fallback: true);
		string language = GetString(args, "language", "eng+spa");
		bool includeWords = GetBool(args, "includeWords", fallback: true);
		JsonObject jsonObject = await OcrEngine.ReadScreenAsync(ResolveCaptureWindow(args, activeWindowOnly), language, includeWords);
		AuditLog.Write("ocr_screen", new
		{
			activeWindowOnly = activeWindowOnly,
			processName = GetString(args, "processName", ""),
			titleContains = GetString(args, "titleContains", ""),
			language = language,
			textLength = (jsonObject["text"]?.GetValue<string>()?.Length).GetValueOrDefault(),
			screenshotPath = jsonObject["screenshotPath"]?.GetValue<string>()
		});
		return jsonObject;
	}

	public static async Task<JsonObject> FindTextAsync(JsonElement args)
	{
		string text = RequireString(args, "text");
		bool activeWindowOnly = GetBool(args, "activeWindowOnly", fallback: true);
		string language = GetString(args, "language", "eng+spa");
		ActiveWindowInfo targetWindow = ResolveCaptureWindow(args, activeWindowOnly);
		JsonObject jsonObject = await OcrEngine.FindTextAsync(text, targetWindow, language);
		AuditLog.Write("find_text", new
		{
			querySha256 = HashString(text),
			found = (jsonObject["found"]?.GetValue<bool>() ?? false)
		});
		return jsonObject;
	}

	public static JsonObject VisualObserve(JsonElement args)
	{
		return ComputerObserveActiveWindow(args);
	}

	public static JsonObject VisualDetectActiveWindow()
	{
		JsonObject jsonObject = new JsonObject
		{
			["activeWindow"] = DesktopState.ActiveWindowJson(DesktopState.GetActiveWindow()),
			["cursor"] = new JsonObject
			{
				["x"] = Cursor.Position.X,
				["y"] = Cursor.Position.Y
			}
		};
		AuditLog.Write("visual.detect_active_window", jsonObject);
		return jsonObject;
	}

	public static async Task<JsonObject> VisualFindTextAsync(JsonElement args)
	{
		EnsureTargetIfPresent(args);
		JsonObject jsonObject = await FindTextAsync(args);
		AuditLog.Write("visual.find_text", new
		{
			querySha256 = HashString(RequireString(args, "text")),
			found = (jsonObject["found"]?.GetValue<bool>() ?? false)
		});
		return jsonObject;
	}

	public static async Task<JsonObject> VisualClickTextAsync(JsonElement args)
	{
		GuardInputAllowed(args, "visual.click_text");
		if (!GetBool(args, "preserveTransientUi", fallback: false))
		{
			EnsureTargetIfPresent(args);
		}
		JsonObject jsonObject = await FindTextAsync(args);
		if (!(jsonObject["matches"] is JsonArray { Count: not 0 } jsonArray))
		{
			throw new McpException(-32210, "OCR did not return a clickable word box for the requested text.");
		}
		JsonObject jsonObject2 = (SelectVisualClickMatch(jsonArray, args, jsonObject) as JsonObject) ?? throw new McpException(-32211, "OCR match payload did not contain a word object.");
		JsonObject obj = (jsonObject2["bounds"] as JsonObject) ?? throw new McpException(-32212, "OCR match did not include bounds.");
		int num = NodeInt(obj, "left");
		int num2 = NodeInt(obj, "top");
		int num3 = NodeInt(obj, "width");
		int num4 = NodeInt(obj, "height");
		(int, int) tuple = TargetWindowOffset(jsonObject["targetWindow"] as JsonObject, jsonObject["captureBounds"] as JsonObject);
		int num5 = tuple.Item1 + num + Math.Max(1, num3 / 2);
		int num6 = tuple.Item2 + num2 + Math.Max(1, num4 / 2);
		string text = GetString(args, "clickBackend", "sendinput_absolute");
		JsonObject jsonObject3 = InputController.Click(num5, num6, "left", 1, text);
		JsonObject jsonObject4 = Ok("text_clicked", new JsonObject
		{
			["querySha256"] = HashString(RequireString(args, "text")),
			["x"] = num5,
			["y"] = num6,
			["clickBackend"] = text,
			["clickDetail"] = jsonObject3.DeepClone(),
			["coordinateOffset"] = new JsonObject
			{
				["x"] = tuple.Item1,
				["y"] = tuple.Item2
			},
			["match"] = jsonObject2.DeepClone(),
			["ocr"] = jsonObject.DeepClone()
		});
		AuditLog.Write("visual.click_text", jsonObject4);
		return jsonObject4;
	}

	public static JsonObject VisualDetectModal(JsonElement args)
	{
		WindowTarget target = TargetFromArgs(args);
		ActiveWindowInfo activeWindowInfo = (HasTarget(args) ? WindowController.EnsureInteractive(target, GetInt(args, "waitMs", 5000)).Window : DesktopState.GetActiveWindow());
		List<JsonNode?> source = AccessibilityReader.ReadWindow(activeWindowInfo, Math.Clamp(GetInt(args, "maxDepth", 5), 1, 10), Math.Clamp(GetInt(args, "maxElements", 300), 10, 2000));
		JsonArray jsonArray = new JsonArray();
		foreach (JsonObject item in source.OfType<JsonObject>())
		{
			int num = NodeInt(item, "depth");
			string text = item["controlType"]?.GetValue<string>() ?? "";
			string text2 = item["className"]?.GetValue<string>() ?? "";
			string text3 = item["name"]?.GetValue<string>() ?? "";
			if (num > 0 && (text == "ControlType.Window" || text2 == "#32770" || text3.Contains("diálogo", StringComparison.OrdinalIgnoreCase) || text3.Contains("dialog", StringComparison.OrdinalIgnoreCase)))
			{
				jsonArray.Add(item.DeepClone());
			}
		}
		JsonObject jsonObject = new JsonObject
		{
			["modalLikely"] = jsonArray.Count > 0,
			["count"] = jsonArray.Count,
			["targetWindow"] = DesktopState.ActiveWindowJson(activeWindowInfo),
			["modals"] = jsonArray
		};
		AuditLog.Write("visual.detect_modal", jsonObject);
		return jsonObject;
	}

	public static JsonObject UiaClick(JsonElement args)
	{
		//IL_0124: Unknown result type (might be due to invalid IL or missing references)
		//IL_012a: Unknown result type (might be due to invalid IL or missing references)
		//IL_02da: Unknown result type (might be due to invalid IL or missing references)
		//IL_02df: Unknown result type (might be due to invalid IL or missing references)
		GuardInputAllowed(args, "uia.click");
		int waitMs = GetInt(args, "waitMs", 5000);
		WindowTarget target = (HasTarget(args) ? TargetFromArgs(args) : new WindowTarget(((IntPtr)DesktopState.GetActiveWindow()?.Handle).ToInt64(), "", "", "", "", ""));
		bool flag = GetBool(args, "preserveTransientUi", fallback: false);
		ActiveWindowInfo activeWindowInfo = (flag ? (WindowController.Find(target) ?? DesktopState.GetActiveWindow() ?? throw new McpException(-32031, "No active or target window was available for transient UI click.")) : WindowController.EnsureInteractive(target, waitMs).Window);
		string nameContains = GetString(args, "nameContains", GetString(args, "name", ""));
		string automationId = GetString(args, "automationId", "");
		string text = GetString(args, "controlType", "");
		bool flag2 = false;
		bool flag3 = false;
		string text2 = (flag ? "desktop_transient_first" : "target_window");
		AutomationMatch automationMatch = new AutomationMatch(null, "", "", "", "", default(Rect), double.NegativeInfinity);
		if (flag && GetBool(args, "desktopFallback", fallback: true))
		{
			automationMatch = FindAutomationElementInDesktop(nameContains, automationId, text);
			flag2 = (object)automationMatch.Element != null;
			if ((object)automationMatch.Element == null && !string.IsNullOrWhiteSpace(text))
			{
				automationMatch = FindAutomationElementInDesktop(nameContains, automationId, "");
				flag2 = (object)automationMatch.Element != null;
				flag3 = (object)automationMatch.Element != null;
				text2 = (((object)automationMatch.Element != null) ? "desktop_transient_relaxed_control_type" : text2);
			}
		}
		if ((object)automationMatch.Element == null)
		{
			automationMatch = FindAutomationElement(activeWindowInfo.Handle, nameContains, automationId, text);
			text2 = (flag ? "target_window_after_transient_desktop" : text2);
		}
		if ((object)automationMatch.Element == null && !string.IsNullOrWhiteSpace(text))
		{
			automationMatch = FindAutomationElement(activeWindowInfo.Handle, nameContains, automationId, "");
			flag3 = (object)automationMatch.Element != null;
		}
		if ((object)automationMatch.Element == null && GetBool(args, "desktopFallback", fallback: true))
		{
			automationMatch = FindAutomationElementInDesktop(nameContains, automationId, text);
			flag2 = (object)automationMatch.Element != null;
			text2 = (((object)automationMatch.Element != null) ? "desktop" : text2);
			if ((object)automationMatch.Element == null && !string.IsNullOrWhiteSpace(text))
			{
				automationMatch = FindAutomationElementInDesktop(nameContains, automationId, "");
				flag2 = (object)automationMatch.Element != null;
				flag3 = (object)automationMatch.Element != null;
				text2 = (((object)automationMatch.Element != null) ? "desktop_relaxed_control_type" : text2);
			}
		}
		if ((object)automationMatch.Element == null)
		{
			throw new McpException(-32230, "No matching UI Automation element was found for uia.click.");
		}
		Rect bounds = automationMatch.Bounds;
		int num = (int)Math.Round(bounds.Left + bounds.Width / 2.0);
		int num2 = (int)Math.Round(bounds.Top + bounds.Height / 2.0);
		string text3 = GetString(args, "button", "left").ToLowerInvariant();
		int num3 = Math.Clamp(GetInt(args, "clicks", 1), 1, 3);
		string text4 = GetString(args, "clickBackend", "sendinput_absolute");
		JsonObject jsonObject = InputController.Click(num, num2, text3, num3, text4);
		string patternName;
		string status;
		JsonObject jsonObject2 = (GetBool(args, "patternFallback", fallback: false) ? TryRunAutomationClickPattern(automationMatch.Element, out patternName, out status) : new JsonObject
		{
			["attempted"] = false,
			["pattern"] = "",
			["status"] = "not_requested"
		});
		Thread.Sleep(200);
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		NativeMethods.PointStruct cursorPosition = NativeMethods.GetCursorPosition();
		JsonObject jsonObject3 = Ok("uia_element_clicked", new JsonObject
		{
			["x"] = num,
			["y"] = num2,
			["uiaCoordinateSpace"] = "per_monitor_aware_screen",
			["button"] = text3,
			["clicks"] = num3,
			["clickBackend"] = text4,
			["clickDetail"] = jsonObject.DeepClone(),
			["patternFallback"] = jsonObject2.DeepClone(),
			["desktopFallbackUsed"] = flag2,
			["relaxedControlType"] = flag3,
			["searchScope"] = text2,
			["preserveTransientUi"] = flag,
			["targetWindow"] = DesktopState.ActiveWindowJson(activeWindowInfo),
			["activeWindow"] = DesktopState.ActiveWindowJson(activeWindow),
			["cursorAfterClick"] = new JsonObject
			{
				["x"] = cursorPosition.X,
				["y"] = cursorPosition.Y
			},
			["element"] = new JsonObject
			{
				["name"] = automationMatch.Name,
				["controlType"] = automationMatch.ControlType,
				["automationId"] = automationMatch.AutomationId,
				["className"] = automationMatch.ClassName,
				["bounds"] = new JsonObject
				{
					["left"] = (int)Math.Round(bounds.Left),
					["top"] = (int)Math.Round(bounds.Top),
					["width"] = (int)Math.Round(bounds.Width),
					["height"] = (int)Math.Round(bounds.Height)
				}
			},
			["foregroundConfirmedBeforeClick"] = NativeMethods.GetForegroundWindow() == activeWindowInfo.Handle
		});
		AuditLog.Write("uia.click", jsonObject3);
		return jsonObject3;
	}

	private static JsonObject TryRunAutomationClickPattern(AutomationElement element, out string patternName, out string status)
	{
		patternName = "";
		status = "not_supported";
		try
		{
			if (element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var patternObject) && patternObject is ExpandCollapsePattern expandCollapsePattern)
			{
				patternName = "ExpandCollapsePattern";
				expandCollapsePattern.Expand();
				status = "expanded";
				return new JsonObject
				{
					["attempted"] = true,
					["pattern"] = patternName,
					["status"] = status
				};
			}
			if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var patternObject2) && patternObject2 is InvokePattern invokePattern)
			{
				patternName = "InvokePattern";
				invokePattern.Invoke();
				status = "invoked";
				return new JsonObject
				{
					["attempted"] = true,
					["pattern"] = patternName,
					["status"] = status
				};
			}
		}
		catch (Exception ex)
		{
			status = "failed";
			return new JsonObject
			{
				["attempted"] = true,
				["pattern"] = patternName,
				["status"] = status,
				["error"] = ex.Message
			};
		}
		return new JsonObject
		{
			["attempted"] = false,
			["pattern"] = patternName,
			["status"] = status
		};
	}

	private static AutomationMatch FindAutomationElement(nint hwnd, string nameContains, string automationId, string controlType)
	{
		//IL_0029: Unknown result type (might be due to invalid IL or missing references)
		//IL_002f: Unknown result type (might be due to invalid IL or missing references)
		try
		{
			return FindAutomationElementInRoot(AutomationElement.FromHandle(hwnd), nameContains, automationId, controlType);
		}
		catch
		{
			return new AutomationMatch(null, "", "", "", "", default(Rect), double.NegativeInfinity);
		}
	}

	private static AutomationMatch FindAutomationElementInDesktop(string nameContains, string automationId, string controlType)
	{
		//IL_0028: Unknown result type (might be due to invalid IL or missing references)
		//IL_002e: Unknown result type (might be due to invalid IL or missing references)
		try
		{
			return FindAutomationElementInRoot(AutomationElement.RootElement, nameContains, automationId, controlType);
		}
		catch
		{
			return new AutomationMatch(null, "", "", "", "", default(Rect), double.NegativeInfinity);
		}
	}

	private static AutomationMatch FindAutomationElementInRoot(AutomationElement root, string nameContains, string automationId, string controlType)
	{
		//IL_0027: Unknown result type (might be due to invalid IL or missing references)
		//IL_002d: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a2: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a7: Unknown result type (might be due to invalid IL or missing references)
		//IL_021e: Unknown result type (might be due to invalid IL or missing references)
		AutomationElementCollection automationElementCollection = root.FindAll(TreeScope.Subtree, BuildAutomationCondition(nameContains, automationId, controlType));
		AutomationMatch automationMatch = new AutomationMatch(null, "", "", "", "", default(Rect), double.NegativeInfinity);
		for (int i = 0; i < automationElementCollection.Count; i++)
		{
			AutomationElement automationElement = automationElementCollection[i];
			AutomationElement.AutomationElementInformation current;
			try
			{
				current = automationElement.Current;
			}
			catch
			{
				continue;
			}
			string text = current.Name ?? "";
			string text2 = current.AutomationId ?? "";
			string text3 = current.ControlType?.ProgrammaticName ?? "";
			Rect boundingRectangle = current.BoundingRectangle;
			if (current.IsEnabled && !current.IsOffscreen && !(boundingRectangle.Width < 4.0) && !(boundingRectangle.Height < 4.0) && !(boundingRectangle.Left <= -32000.0) && !(boundingRectangle.Top <= -32000.0) && (string.IsNullOrWhiteSpace(nameContains) || text.Contains(nameContains, StringComparison.OrdinalIgnoreCase)) && (string.IsNullOrWhiteSpace(automationId) || text2.Equals(automationId, StringComparison.OrdinalIgnoreCase)) && (string.IsNullOrWhiteSpace(controlType) || text3.EndsWith(controlType, StringComparison.OrdinalIgnoreCase) || text3.Contains(controlType, StringComparison.OrdinalIgnoreCase)))
			{
				double num = 0.0;
				if (!string.IsNullOrWhiteSpace(nameContains) && text.Equals(nameContains, StringComparison.OrdinalIgnoreCase))
				{
					num += 1000.0;
				}
				if (!string.IsNullOrWhiteSpace(automationId) && text2.Equals(automationId, StringComparison.OrdinalIgnoreCase))
				{
					num += 900.0;
				}
				if (!string.IsNullOrWhiteSpace(controlType) && text3.EndsWith(controlType, StringComparison.OrdinalIgnoreCase))
				{
					num += 250.0;
				}
				num += Math.Min(100.0, boundingRectangle.Width * boundingRectangle.Height / 10000.0);
				if (num > automationMatch.Score)
				{
					automationMatch = new AutomationMatch(automationElement, text, text3, text2, current.ClassName ?? "", boundingRectangle, num);
				}
			}
		}
		return automationMatch;
	}

	private static System.Windows.Automation.Condition BuildAutomationCondition(string nameContains, string automationId, string controlType)
	{
		List<System.Windows.Automation.Condition> list = new List<System.Windows.Automation.Condition>();
		if (!string.IsNullOrWhiteSpace(automationId))
		{
			list.Add(new PropertyCondition(AutomationElement.AutomationIdProperty, automationId));
		}
		if (!string.IsNullOrWhiteSpace(controlType))
		{
			ControlType controlType2 = ControlTypeFromName(controlType);
			if (controlType2 != null)
			{
				list.Add(new PropertyCondition(AutomationElement.ControlTypeProperty, controlType2));
			}
		}
		return list.Count switch
		{
			0 => System.Windows.Automation.Condition.TrueCondition, 
			1 => list[0], 
			_ => new AndCondition(list.ToArray()), 
		};
	}

	private static ControlType? ControlTypeFromName(string controlType)
	{
		string text = controlType.Trim();
		if (text.StartsWith("ControlType.", StringComparison.OrdinalIgnoreCase))
		{
			string text2 = text;
			int length = "ControlType.".Length;
			text = text2.Substring(length, text2.Length - length);
		}
		return text.ToLowerInvariant() switch
		{
			"button" => ControlType.Button, 
			"checkbox" => ControlType.CheckBox, 
			"combobox" => ControlType.ComboBox, 
			"document" => ControlType.Document, 
			"edit" => ControlType.Edit, 
			"hyperlink" => ControlType.Hyperlink, 
			"image" => ControlType.Image, 
			"list" => ControlType.List, 
			"listitem" => ControlType.ListItem, 
			"menu" => ControlType.Menu, 
			"menubar" => ControlType.MenuBar, 
			"menuitem" => ControlType.MenuItem, 
			"pane" => ControlType.Pane, 
			"radiobutton" => ControlType.RadioButton, 
			"tab" => ControlType.Tab, 
			"tabitem" => ControlType.TabItem, 
			"text" => ControlType.Text, 
			"tree" => ControlType.Tree, 
			"treeitem" => ControlType.TreeItem, 
			"window" => ControlType.Window, 
			_ => null, 
		};
	}

	private static ActiveWindowInfo? ResolveCaptureWindow(JsonElement args, bool activeWindowOnly)
	{
		if (GetBool(args, "captureFullScreen", fallback: false))
		{
			return null;
		}
		string text = GetString(args, "processName", "");
		string text2 = GetString(args, "titleContains", "");
		if (!string.IsNullOrWhiteSpace(text) || !string.IsNullOrWhiteSpace(text2))
		{
			return DesktopState.FindWindow(text, text2);
		}
		if (!activeWindowOnly)
		{
			return null;
		}
		return DesktopState.GetActiveWindow();
	}

	private static void EnsureTargetIfPresent(JsonElement args)
	{
		if (HasTarget(args))
		{
			WindowController.EnsureInteractive(TargetFromArgs(args), GetInt(args, "waitMs", 5000));
		}
	}

	private static bool HasTarget(JsonElement args)
	{
		if (args.ValueKind == JsonValueKind.Object)
		{
			if (!args.TryGetProperty("hwnd", out var value) && !args.TryGetProperty("handle", out value) && (!args.TryGetProperty("processName", out var value2) || string.IsNullOrWhiteSpace(value2.GetString())) && (!args.TryGetProperty("titleContains", out var value3) || string.IsNullOrWhiteSpace(value3.GetString())) && (!args.TryGetProperty("name", out var value4) || string.IsNullOrWhiteSpace(value4.GetString())))
			{
				if (args.TryGetProperty("path", out var value5))
				{
					return !string.IsNullOrWhiteSpace(value5.GetString());
				}
				return false;
			}
			return true;
		}
		return false;
	}

	private static JsonNode? SelectVisualClickMatch(JsonArray matches, JsonElement args, JsonObject result)
	{
		(int, int) tuple = TargetWindowOffset(result["targetWindow"] as JsonObject, result["captureBounds"] as JsonObject);
		ActiveWindowInfo activeWindowInfo = null;
		if (HasTarget(args))
		{
			activeWindowInfo = WindowController.Find(TargetFromArgs(args));
		}
		JsonNode jsonNode = null;
		double num = double.NegativeInfinity;
		for (int i = 0; i < matches.Count; i++)
		{
			JsonObject jsonObject = matches[i] as JsonObject;
			JsonObject jsonObject2 = jsonObject?["bounds"] as JsonObject;
			if (jsonObject == null || jsonObject2 == null)
			{
				continue;
			}
			int num2 = NodeInt(jsonObject2, "left");
			int num3 = NodeInt(jsonObject2, "top");
			int num4 = NodeInt(jsonObject2, "width");
			int num5 = NodeInt(jsonObject2, "height");
			int num6 = tuple.Item1 + num2 + Math.Max(1, num4 / 2);
			int num7 = tuple.Item2 + num3 + Math.Max(1, num5 / 2);
			double num8 = (jsonObject["confidence"]?.GetValue<double>() ?? 0.0) - (double)i;
			if ((object)activeWindowInfo != null)
			{
				NativeMethods.Rect rect = activeWindowInfo.Rect;
				if (num6 >= rect.Left - 12 && num6 <= rect.Right + 12 && num7 >= rect.Top - 12 && num7 <= rect.Bottom + 260)
				{
					num8 += 10000.0;
				}
			}
			if (num8 > num)
			{
				num = num8;
				jsonNode = jsonObject;
			}
		}
		return jsonNode ?? matches[0];
	}

	public static (int x, int y) TargetWindowOffset(JsonObject? targetWindow, JsonObject? captureBounds = null)
	{
		if (!(targetWindow?["bounds"] is JsonObject obj))
		{
			if (captureBounds != null)
			{
				return (x: NodeInt(captureBounds, "left"), y: NodeInt(captureBounds, "top"));
			}
			return (x: 0, y: 0);
		}
		return (x: NodeInt(obj, "left"), y: NodeInt(obj, "top"));
	}

	private static int NodeInt(JsonObject obj, string property)
	{
		if (obj[property] is JsonValue jsonValue && jsonValue.TryGetValue<int>(out var value))
		{
			return value;
		}
		if (obj[property] is JsonValue jsonValue2 && jsonValue2.TryGetValue<long>(out var value2))
		{
			return (int)value2;
		}
		return 0;
	}

	private static string ProcessNameGuess(string name)
	{
		string text = name.Trim();
		if (text.Equals("edge", StringComparison.OrdinalIgnoreCase) || text.Equals("microsoft edge", StringComparison.OrdinalIgnoreCase))
		{
			return "msedge";
		}
		if (text.Equals("chrome", StringComparison.OrdinalIgnoreCase) || text.Equals("google chrome", StringComparison.OrdinalIgnoreCase))
		{
			return "chrome";
		}
		if (text.Equals("word", StringComparison.OrdinalIgnoreCase) || text.Equals("microsoft word", StringComparison.OrdinalIgnoreCase) || text.Equals("winword", StringComparison.OrdinalIgnoreCase))
		{
			return "winword";
		}
		if (text.Equals("powerpoint", StringComparison.OrdinalIgnoreCase) || text.Equals("microsoft powerpoint", StringComparison.OrdinalIgnoreCase) || text.Equals("powerpnt", StringComparison.OrdinalIgnoreCase))
		{
			return "powerpnt";
		}
		return Path.GetFileNameWithoutExtension(text.Replace("\"", ""));
	}

	private static ActiveWindowInfo? WaitForShellSearchWindow(int waitMs)
	{
		DateTime dateTime = DateTime.UtcNow.AddMilliseconds(Math.Clamp(waitMs, 100, 10000));
		do
		{
			ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
			if (IsShellSearchWindow(activeWindow))
			{
				return activeWindow;
			}
			Thread.Sleep(80);
		}
		while (DateTime.UtcNow < dateTime);
		if (!IsShellSearchWindow(DesktopState.GetActiveWindow()))
		{
			return null;
		}
		return DesktopState.GetActiveWindow();
	}

	private static bool IsShellSearchWindow(ActiveWindowInfo? window)
	{
		if ((object)window == null)
		{
			return false;
		}
		if (!window.ProcessName.Contains("SearchHost", StringComparison.OrdinalIgnoreCase) && !window.ProcessName.Contains("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) && !window.Title.Equals("Buscar", StringComparison.OrdinalIgnoreCase) && !window.Title.Equals("Inicio", StringComparison.OrdinalIgnoreCase))
		{
			return window.Title.Contains("Search", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	private static bool ProcessMatches(string actual, string expected)
	{
		if (string.IsNullOrWhiteSpace(expected))
		{
			return true;
		}
		if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
		{
			return actual.Equals(Path.GetFileNameWithoutExtension(expected), StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	public static JsonObject VisualCaptureBaseline(JsonElement args)
	{
		string name = RequireString(args, "name");
		bool activeWindowOnly = GetBool(args, "activeWindowOnly", fallback: true);
		ActiveWindowInfo targetWindow = ResolveCaptureWindow(args, activeWindowOnly);
		JsonObject jsonObject = VisualInspector.CaptureBaseline(name, targetWindow, activeWindowOnly);
		AuditLog.Write("visual_capture_baseline", jsonObject);
		return jsonObject;
	}

	public static JsonObject VisualCompareToBaseline(JsonElement args)
	{
		string name = RequireString(args, "name");
		bool activeWindowOnly = GetBool(args, "activeWindowOnly", fallback: true);
		int threshold = Math.Clamp(GetInt(args, "threshold", 28), 1, 255);
		ActiveWindowInfo targetWindow = ResolveCaptureWindow(args, activeWindowOnly);
		JsonObject jsonObject = VisualInspector.CompareToBaseline(name, targetWindow, threshold);
		AuditLog.Write("visual_compare_to_baseline", new
		{
			name = name,
			activeWindowOnly = activeWindowOnly,
			processName = GetString(args, "processName", ""),
			titleContains = GetString(args, "titleContains", ""),
			threshold = threshold,
			changedRatio = (jsonObject["changedRatio"]?.GetValue<double>() ?? 0.0)
		});
		return jsonObject;
	}

	public static JsonObject VisualDetectFlicker(JsonElement args)
	{
		int durationMs = Math.Clamp(GetInt(args, "durationMs", 1200), 200, 10000);
		int samples = Math.Clamp(GetInt(args, "samples", 6), 3, 30);
		bool activeWindowOnly = GetBool(args, "activeWindowOnly", fallback: true);
		int threshold = Math.Clamp(GetInt(args, "threshold", 28), 1, 255);
		ActiveWindowInfo targetWindow = ResolveCaptureWindow(args, activeWindowOnly);
		JsonObject jsonObject = VisualInspector.DetectFlicker(durationMs, samples, targetWindow, threshold);
		AuditLog.Write("visual_detect_flicker", jsonObject);
		return jsonObject;
	}

	public static JsonObject VisualDetectLayoutShift(JsonElement args)
	{
		int durationMs = Math.Clamp(GetInt(args, "durationMs", 1200), 200, 10000);
		int maxDepth = Math.Clamp(GetInt(args, "maxDepth", 4), 1, 10);
		int maxElements = Math.Clamp(GetInt(args, "maxElements", 300), 10, 2000);
		int minShiftPx = Math.Clamp(GetInt(args, "minShiftPx", 3), 1, 200);
		bool activeWindowOnly = GetBool(args, "activeWindowOnly", fallback: true);
		ActiveWindowInfo targetWindow = ResolveCaptureWindow(args, activeWindowOnly);
		JsonObject jsonObject = VisualInspector.DetectLayoutShift(durationMs, maxDepth, maxElements, minShiftPx, targetWindow);
		AuditLog.Write("visual_detect_layout_shift", jsonObject);
		return jsonObject;
	}

	public static JsonObject VisualDetectBugs(JsonElement args)
	{
		int maxDepth = Math.Clamp(GetInt(args, "maxDepth", 5), 1, 10);
		int maxElements = Math.Clamp(GetInt(args, "maxElements", 500), 10, 2000);
		bool activeWindowOnly = GetBool(args, "activeWindowOnly", fallback: true);
		ActiveWindowInfo targetWindow = ResolveCaptureWindow(args, activeWindowOnly);
		JsonObject jsonObject = VisualInspector.DetectBugs(maxDepth, maxElements, targetWindow);
		AuditLog.Write("visual_detect_bugs", new
		{
			issueCount = (jsonObject["issueCount"]?.GetValue<int>() ?? 0)
		});
		return jsonObject;
	}

	public static Task<JsonObject> VisualQaScanAsync(JsonElement args)
	{
		return AutonomyController.VisualQaScanAsync(args);
	}

	public static JsonObject Move(JsonElement args)
	{
		int num = RequireInt(args, "x");
		int num2 = RequireInt(args, "y");
		NativeMethods.SetCursorPos(num, num2);
		AuditLog.Write("move", new
		{
			x = num,
			y = num2,
			activeWindow = DesktopState.GetActiveWindow()?.Title
		});
		return Ok("mouse_moved", new JsonObject
		{
			["x"] = num,
			["y"] = num2
		});
	}

	public static JsonObject FocusWindow(JsonElement args)
	{
		string processName = GetString(args, "processName", "");
		string titleContains = GetString(args, "titleContains", "");
		int num = Math.Clamp(GetInt(args, "waitMs", 3000), 0, 30000);
		DateTime dateTime = DateTime.UtcNow.AddMilliseconds(num);
		Process process = null;
		do
		{
			process = Process.GetProcesses().Where(delegate(Process p)
			{
				try
				{
					if (p.MainWindowHandle == IntPtr.Zero)
					{
						return false;
					}
					if (!string.IsNullOrWhiteSpace(processName) && !p.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase))
					{
						return false;
					}
					if (!string.IsNullOrWhiteSpace(titleContains) && !p.MainWindowTitle.Contains(titleContains, StringComparison.OrdinalIgnoreCase))
					{
						return false;
					}
					return true;
				}
				catch
				{
					return false;
				}
			}).OrderByDescending(delegate(Process p)
			{
				try
				{
					return p.StartTime;
				}
				catch
				{
					return DateTime.MinValue;
				}
			})
				.FirstOrDefault();
			if (process != null)
			{
				break;
			}
			Thread.Sleep(100);
		}
		while (DateTime.UtcNow < dateTime);
		if (process == null)
		{
			throw new McpException(-32020, "No matching foreground-capable window was found.");
		}
		NativeMethods.ShowWindow(process.MainWindowHandle, 9);
		Thread.Sleep(100);
		bool flag = NativeMethods.SetForegroundWindow(process.MainWindowHandle);
		Thread.Sleep(250);
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		bool flag2 = activeWindow?.Handle == process.MainWindowHandle;
		AuditLog.Write("focus_window", new
		{
			processName = processName,
			titleContains = titleContains,
			targetProcess = process.ProcessName,
			targetTitle = process.MainWindowTitle,
			setForeground = flag,
			focused = flag2,
			activeWindow = activeWindow?.Title
		});
		return Ok("focus_attempted", new JsonObject
		{
			["processName"] = process.ProcessName,
			["title"] = process.MainWindowTitle,
			["handle"] = ((IntPtr)process.MainWindowHandle).ToInt64(),
			["setForeground"] = flag,
			["focused"] = flag2,
			["activeWindow"] = DesktopState.ActiveWindowJson(activeWindow)
		});
	}

	public static JsonObject Click(JsonElement args)
	{
		GuardInputAllowed(args, "click");
		int num = RequireInt(args, "x");
		int num2 = RequireInt(args, "y");
		string text = GetString(args, "button", "left").ToLowerInvariant();
		int num3 = Math.Clamp(GetInt(args, "clicks", 1), 1, 3);
		string text2 = GetString(args, "clickBackend", "sendinput_absolute");
		JsonObject jsonObject = InputController.Click(num, num2, text, num3, text2);
		AuditLog.Write("click", new
		{
			x = num,
			y = num2,
			button = text,
			clicks = num3,
			clickBackend = text2,
			activeWindow = DesktopState.GetActiveWindow()?.Title
		});
		return Ok("clicked", new JsonObject
		{
			["x"] = num,
			["y"] = num2,
			["button"] = text,
			["clicks"] = num3,
			["clickBackend"] = text2,
			["clickDetail"] = jsonObject.DeepClone()
		});
	}

	public static JsonObject TypeText(JsonElement args)
	{
		GuardInputAllowed(args, "type_text");
		string text = RequireString(args, "text");
		InputController.TypeText(text);
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		AuditLog.Write("type_text", new
		{
			textLength = text.Length,
			textSha256 = HashString(text),
			activeWindow = activeWindow?.Title
		});
		return Ok("typed", new JsonObject
		{
			["textLength"] = text.Length,
			["textSha256"] = HashString(text)
		});
	}

	public static JsonObject Hotkey(JsonElement args)
	{
		GuardInputAllowed(args, "hotkey");
		string text = RequireString(args, "keys");
		InputController.Hotkey(text);
		AuditLog.Write("hotkey", new
		{
			keys = text,
			activeWindow = DesktopState.GetActiveWindow()?.Title
		});
		return Ok("hotkey_sent", new JsonObject { ["keys"] = text });
	}

	public static JsonObject Scroll(JsonElement args)
	{
		GuardInputAllowed(args, "scroll");
		int num = RequireInt(args, "amount");
		InputController.Scroll(num);
		AuditLog.Write("scroll", new
		{
			amount = num,
			activeWindow = DesktopState.GetActiveWindow()?.Title
		});
		return Ok("scrolled", new JsonObject { ["amount"] = num });
	}

	public static async Task<JsonObject> EngineRunDeclarativeFlowAsync(JsonElement args)
	{
		if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("locator", out var value) || !args.TryGetProperty("action", out var actionEl))
		{
			throw new McpException(-32602, "engine.run_declarative_flow requires locator and action.");
		}
		System.Diagnostics.Stopwatch flowSw = System.Diagnostics.Stopwatch.StartNew();
		try
		{
			JsonObject locator = JsonNode.Parse(value.GetRawText())?.AsObject() ?? throw new McpException(-32602, "Invalid locator.");
			JsonElement value2;
			JsonObject targetWindow = ((!args.TryGetProperty("target", out value2)) ? null : JsonNode.Parse(value2.GetRawText())?.AsObject());
			
			System.Diagnostics.Stopwatch locatorSw = System.Diagnostics.Stopwatch.StartNew();
			JsonObject jsonObject = await LocatorEngine.LocateAsync(locator, targetWindow);
			locatorSw.Stop();
			
			string text = actionEl.GetString();
			JsonObject actionResult = new JsonObject();
			if (text == "click")
			{
				actionResult = Click(JsonDocument.Parse($"{{\"x\":{jsonObject["x"]},\"y\":{jsonObject["y"]}}}").RootElement);
			}
			else if (text == "double_click")
			{
				actionResult = Click(JsonDocument.Parse($"{{\"x\":{jsonObject["x"]},\"y\":{jsonObject["y"]},\"clicks\":2}}").RootElement);
			}
			else if (text == "hover")
			{
				actionResult = Move(JsonDocument.Parse($"{{\"x\":{jsonObject["x"]},\"y\":{jsonObject["y"]}}}").RootElement);
			}
			else
			{
				throw new McpException(-32602, "Unsupported action: " + text);
			}
			
			flowSw.Stop();
			JsonObject flowResult = new JsonObject
			{
				["locatorResult"] = jsonObject,
				["actionResult"] = actionResult,
				["telemetry"] = new JsonObject {
					["locatorLatencyMs"] = locatorSw.Elapsed.TotalMilliseconds,
					["totalLatencyMs"] = flowSw.Elapsed.TotalMilliseconds
				}
			};
			
			if (args.TryGetProperty("assert", out var value4))
			{
				JsonObject assertionObj = JsonNode.Parse(value4.GetRawText())?.AsObject();
				if (assertionObj != null)
				{
					await Task.Delay(500);
					flowResult["assertPassed"] = await AssertionRunner.AssertAsync(assertionObj);
				}
			}
			return flowResult;
		}
		catch (Exception ex)
		{
			flowSw.Stop();
			// Generate Forensic Fixture
			string fixtureId = $"fixture_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}";
			string fixturePath = "";
			try
			{
				CapturePngFrame frame = ScreenCapture.CapturePngBytes("auto", true);
				string imgPath = Path.Combine(RuntimePaths.ScreenshotDir, $"{fixtureId}.png");
				File.WriteAllBytes(imgPath, frame.Bytes);
				
				string jsonPath = Path.Combine(RuntimePaths.ScreenshotDir, $"{fixtureId}.json");
				JsonObject fixtureJson = new JsonObject {
					["error"] = ex.Message,
					["args"] = JsonNode.Parse(args.GetRawText()),
					["elapsedMs"] = flowSw.Elapsed.TotalMilliseconds
				};
				File.WriteAllText(jsonPath, fixtureJson.ToJsonString(ProgramJson.Options));
				fixturePath = imgPath;
			}
			catch { /* Ignore fixture generation errors */ }

			throw new McpException(-32000, $"Declarative flow failed: {ex.Message}. Fixture saved to {fixturePath}");
		}
	}

	public static async Task<JsonObject> RunActionBatchAsync(JsonElement args)
	{
		if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("actions", out var value) || value.ValueKind != JsonValueKind.Array)
		{
			throw new McpException(-32602, "run_action_batch requires an actions array.");
		}
		JsonArray results = new JsonArray();
		int index = 0;
		foreach (JsonElement item in value.EnumerateArray())
		{
			if (item.ValueKind != JsonValueKind.Object)
			{
				throw new McpException(-32602, $"Action at index {index} must be an object.");
			}
			string type = GetString(item, "type", "").ToLowerInvariant();
			JsonObject jsonObject;
			switch (type)
			{
			case "focus":
			case "focus_window":
				jsonObject = FocusWindow(item);
				break;
			case "move":
				jsonObject = Move(item);
				break;
			case "click":
				jsonObject = Click(item);
				break;
			case "type":
			case "type_text":
				jsonObject = TypeText(item);
				break;
			case "hotkey":
				jsonObject = Hotkey(item);
				break;
			case "scroll":
				jsonObject = Scroll(item);
				break;
			case "wait":
				jsonObject = WaitAction(item);
				break;
			case "observe":
				jsonObject = await ObserveAsync(item);
				break;
			default:
				throw new McpException(-32602, $"Unsupported batch action type at index {index}: {type}");
			}
			JsonObject value2 = jsonObject;
			results.Add(new JsonObject
			{
				["index"] = index,
				["type"] = type,
				["result"] = value2
			});
			index++;
		}
		AuditLog.Write("run_action_batch", new
		{
			count = index
		});
		return new JsonObject
		{
			["status"] = "batch_completed",
			["count"] = index,
			["results"] = results
		};
	}

	private static JsonObject WaitAction(JsonElement args)
	{
		int num = Math.Clamp(GetInt(args, "durationMs", GetInt(args, "timeoutMs", 250)), 0, 60000);
		Thread.Sleep(num);
		return Ok("waited", new JsonObject { ["durationMs"] = num });
	}

	public static Task<JsonObject> StartStreamAsync(JsonElement args)
	{
		int preferredPort = GetInt(args, "port", 8765);
		int fps = Math.Clamp(GetInt(args, "fps", 15), 1, 60);
		int semanticIntervalMs = Math.Clamp(GetInt(args, "semanticIntervalMs", 250), 100, 5000);
		string captureBackend = ScreenCapture.NormalizeBackend(GetString(args, "captureBackend", "auto"));
		bool allowCaptureFallback = GetBool(args, "allowCaptureFallback", fallback: true);
		JsonObject jsonObject = MjpegStreamServer.Start(preferredPort, fps, semanticIntervalMs, captureBackend, allowCaptureFallback);
		AuditLog.Write("start_stream", jsonObject);
		return Task.FromResult(jsonObject);
	}

	public static Task<JsonObject> StopStreamAsync()
	{
		JsonObject jsonObject = MjpegStreamServer.Stop();
		AuditLog.Write("stop_stream", jsonObject);
		return Task.FromResult(jsonObject);
	}

	public static JsonObject StreamStatus()
	{
		return MjpegStreamServer.Status("stream_status");
	}

	public static JsonObject CaptureBackends()
	{
		return ScreenCapture.BackendsJson();
	}

	public static JsonObject CaptureOutputs()
	{
		return ScreenCapture.OutputsJson();
	}

	public static JsonObject CaptureOnce(JsonElement args)
	{
		string text = ScreenCapture.NormalizeBackend(GetString(args, "captureBackend", "auto"));
		bool allowFallback = GetBool(args, "allowCaptureFallback", fallback: true);
		bool includeImage = GetBool(args, "includeImage", fallback: false);
		CapturePngFrame capturePngFrame = ScreenCapture.CapturePngBytes(text, allowFallback);
		string text2 = Path.Combine(RuntimePaths.ScreenshotDir, $"capture_once_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}.png");
		File.WriteAllBytes(text2, capturePngFrame.Bytes);
		string text3 = Convert.ToHexString(SHA256.HashData(capturePngFrame.Bytes));
		JsonObject jsonObject = new JsonObject
		{
			["status"] = "captured",
			["path"] = text2,
			["sha256"] = text3,
			["bytes"] = capturePngFrame.Bytes.Length,
			["backend"] = capturePngFrame.Backend,
			["requested_backend"] = text,
			["fallback_used"] = capturePngFrame.FallbackUsed,
			["latency_ms"] = capturePngFrame.LatencyMs,
			["bounds"] = capturePngFrame.BoundsJson
		};
		if (includeImage)
		{
			jsonObject["inlineImageBase64"] = Convert.ToBase64String(capturePngFrame.Bytes);
		}
		AuditLog.Write("capture_once", jsonObject);
		return jsonObject;
	}

	public static Task<JsonObject> StartWebRtcStreamAsync(JsonElement args)
	{
		int preferredPort = GetInt(args, "port", 8777);
		int fps = Math.Clamp(GetInt(args, "fps", 3), 1, 10);
		JsonObject jsonObject = WebRtcDataStreamServer.Start(preferredPort, fps);
		AuditLog.Write("start_webrtc_stream", jsonObject);
		return Task.FromResult(jsonObject);
	}

	public static Task<JsonObject> StopWebRtcStreamAsync()
	{
		JsonObject jsonObject = WebRtcDataStreamServer.Stop();
		AuditLog.Write("stop_webrtc_stream", jsonObject);
		return Task.FromResult(jsonObject);
	}

	private static WindowTarget TargetFromArgs(JsonElement args)
	{
		return new WindowTarget(GetOptionalHandle(args), GetString(args, "processName", ""), GetString(args, "titleContains", ""), GetString(args, "name", GetString(args, "app", "")), GetString(args, "path", ""), GetString(args, "arguments", ""));
	}

	private static JsonObject TargetJson(WindowTarget target)
	{
		return new JsonObject
		{
			["hwnd"] = target.Handle,
			["processName"] = target.ProcessName,
			["titleContains"] = target.TitleContains,
			["name"] = target.Name,
			["path"] = (string.IsNullOrWhiteSpace(target.Path) ? "" : target.Path),
			["argumentsSha256"] = (string.IsNullOrWhiteSpace(target.Arguments) ? "" : HashString(target.Arguments))
		};
	}

	private static nint RequireHandle(JsonElement args)
	{
		long? optionalHandle = GetOptionalHandle(args);
		if (!optionalHandle.HasValue)
		{
			throw new McpException(-32602, "Missing required hwnd/handle argument.");
		}
		return new IntPtr(optionalHandle.Value);
	}

	private static long? GetOptionalHandle(JsonElement args)
	{
		if (args.ValueKind != JsonValueKind.Object)
		{
			return null;
		}
		if (TryReadHandle(args, "hwnd", out var handle) || TryReadHandle(args, "handle", out handle))
		{
			return handle;
		}
		return null;
	}

	private static bool TryReadHandle(JsonElement args, string name, out long handle)
	{
		handle = 0L;
		if (!args.TryGetProperty(name, out var value))
		{
			return false;
		}
		if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out handle))
		{
			return true;
		}
		if (value.ValueKind == JsonValueKind.String)
		{
			string text = value.GetString()?.Trim() ?? "";
			if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			{
				string text2 = text;
				return long.TryParse(text2.Substring(2, text2.Length - 2), NumberStyles.HexNumber, null, out handle);
			}
			return long.TryParse(text, out handle);
		}
		return false;
	}

	private static void GuardInputAllowed(JsonElement args, string action)
	{
		BridgePolicy bridgePolicy = PolicyStore.Load();
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		if ((object)activeWindow != null)
		{
			PolicyEngine.ValidateTarget(activeWindow.ProcessName, activeWindow.Title, bridgePolicy);
		}
		if (AutonomyController.HasActiveSession)
		{
			if (!action.StartsWith("popup.", StringComparison.OrdinalIgnoreCase))
			{
				PopupInteractionEngine.AutoInteractBeforeActionSync(args, action);
				activeWindow = DesktopState.GetActiveWindow();
			}
			AutonomyController.AuthorizeInput(action, activeWindow);
		}
		else
		{
			if (bridgePolicy.InputMode.Equals("allow_with_audit", StringComparison.OrdinalIgnoreCase))
			{
				return;
			}
			if (!bridgePolicy.InputMode.Equals("require_approval_phrase", StringComparison.OrdinalIgnoreCase))
			{
				if (bridgePolicy.InputMode.Equals("disabled", StringComparison.OrdinalIgnoreCase))
				{
					throw new McpException(-32003, "Input action '" + action + "' disabled by policy.");
				}
				throw new McpException(-32004, "Unknown policy input mode: " + bridgePolicy.InputMode);
			}
			if (!GetString(args, "approval", "").Equals(bridgePolicy.ApprovalPhrase, StringComparison.Ordinal))
			{
				throw new McpException(-32002, "Action '" + action + "' requires approval phrase.");
			}
		}
	}

	private static JsonObject Ok(string status, JsonObject extra)
	{
		JsonObject jsonObject = new JsonObject { ["status"] = status };
		foreach (KeyValuePair<string, JsonNode> item in extra)
		{
			jsonObject[item.Key] = item.Value?.DeepClone();
		}
		return jsonObject;
	}

	private static bool GetBool(JsonElement args, string name, bool fallback)
	{
		if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value))
		{
			JsonValueKind valueKind = value.ValueKind;
			if (valueKind - 5 <= JsonValueKind.Object)
			{
				return value.GetBoolean();
			}
			if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var result))
			{
				return result;
			}
		}
		return fallback;
	}

	private static int GetInt(JsonElement args, string name, int fallback)
	{
		if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value))
		{
			if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var value2))
			{
				return value2;
			}
			if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out value2))
			{
				return value2;
			}
		}
		return fallback;
	}

	private static int RequireInt(JsonElement args, string name)
	{
		if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value))
		{
			throw new McpException(-32602, "Missing required integer argument: " + name);
		}
		if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var value2))
		{
			return value2;
		}
		if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out value2))
		{
			return value2;
		}
		throw new McpException(-32602, "Invalid integer argument: " + name);
	}

		private static long? GetLongOrNull(JsonElement args, string propertyName)
	{
		if (args.TryGetProperty(propertyName, out JsonElement value) && value.ValueKind == JsonValueKind.Number)
		{
			return value.GetInt64();
		}
		return null;
	}
private static string GetString(JsonElement args, string name, string fallback)
	{
		if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
		{
			return value.GetString() ?? fallback;
		}
		return fallback;
	}

	private static string RequireString(JsonElement args, string name)
	{
		if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
		{
			throw new McpException(-32602, "Missing required string argument: " + name);
		}
		return value.GetString() ?? "";
	}

	private static string[] GetStringArray(JsonElement args, string name, string[] fallback)
	{
		if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value))
		{
			return fallback;
		}
		if (value.ValueKind == JsonValueKind.Array)
		{
			return (from item in value.EnumerateArray()
				where item.ValueKind == JsonValueKind.String
				select item.GetString() ?? "" into item
				where !string.IsNullOrWhiteSpace(item)
				select item).ToArray();
		}
		if (value.ValueKind == JsonValueKind.String)
		{
			return (from item in (value.GetString() ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				where !string.IsNullOrWhiteSpace(item)
				select item).ToArray();
		}
		return fallback;
	}

	private static string HashString(string value)
	{
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
	}

	public static async Task<JsonObject> VisualWaitAndClickAsync(JsonElement args)
	{
		string textToFind = GetString(args, "text", "").ToLowerInvariant();
		int timeoutMs = GetInt(args, "timeoutMs", 2000);
		string action = GetString(args, "action", "click");
		string language = GetString(args, "language", "es");
		if (string.IsNullOrWhiteSpace(textToFind)) throw new McpException(-32602, "text is required");

		DateTime start = DateTime.UtcNow;
		int loopDelayMs = 33;
		int errorCount = 0;

		while ((DateTime.UtcNow - start).TotalMilliseconds < timeoutMs)
		{
			byte[]? frame = MjpegStreamServer.GetLatestFrameBytes();
			if (frame != null && frame.Length > 0)
			{
				try 
				{
					var ocrResult = await OcrEngine.RunWinRtOcrFromBytesAsync(frame, language);
					if (ocrResult != null && ocrResult.Lines != null)
					{
						foreach (var line in ocrResult.Lines)
						{
							if (line.Text.ToLowerInvariant().Contains(textToFind))
							{
								double left = line.Words.Min(w => w.BoundingRect.Left);
								double top = line.Words.Min(w => w.BoundingRect.Top);
								double right = line.Words.Max(w => w.BoundingRect.Right);
								double bottom = line.Words.Max(w => w.BoundingRect.Bottom);

								int virtualLeft = System.Windows.Forms.SystemInformation.VirtualScreen.Left;
								int virtualTop = System.Windows.Forms.SystemInformation.VirtualScreen.Top;

								int centerX = (int)(left + (right - left) / 2) + virtualLeft;
								int centerY = (int)(top + (bottom - top) / 2) + virtualTop;

								int clicks = action == "double_click" ? 2 : 1;
								JsonObject result = InputController.Click(centerX, centerY, "left", clicks, "sendinput_absolute", null);
								
								JsonObject auditPayload = new JsonObject {
									["status"] = "found_and_clicked",
									["latencyMs"] = (DateTime.UtcNow - start).TotalMilliseconds,
									["clickResult"] = result,
									["foundText"] = line.Text,
									["x"] = centerX,
									["y"] = centerY
								};
								AuditLog.Write("visual.wait_and_click", auditPayload);
								return auditPayload;
							}
						}
					}
				}
				catch (Exception ex)
				{
					errorCount++;
					if (errorCount > 10)
					{
						AuditLog.Write("visual.wait_and_click_error", new JsonObject { ["error"] = ex.Message });
						errorCount = 0;
					}
				}
			}
			await Task.Delay(loopDelayMs);
		}

		JsonObject timeoutPayload = new JsonObject {
			["status"] = "timeout",
			["latencyMs"] = (DateTime.UtcNow - start).TotalMilliseconds
		};
		AuditLog.Write("visual.wait_and_click", timeoutPayload);
		return timeoutPayload;
	}
}
