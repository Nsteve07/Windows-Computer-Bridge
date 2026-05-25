using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows;
using System.Windows.Automation;

namespace WindowsComputerBridge;

internal static class WindowController
{
	private sealed record ForegroundAttempt(ActiveWindowInfo Window, bool SetForegroundResult, bool ForegroundConfirmed, bool FallbackUsed);

	public sealed record InputFocusAttempt(bool Attempted, bool Focused, string ControlType, string Name, int? ClickX, int? ClickY, string Method);

	private sealed record InputCandidate(AutomationElement Element, double Score, Rect Bounds, string ControlType, string Name, bool KeyboardFocusable);

	public static List<ActiveWindowInfo> ListWindows(string processName, string titleContains)
	{
		return DesktopState.ListWindows(processName, titleContains);
	}

	public static ActiveWindowInfo? Find(WindowTarget target)
	{
		if (target.Handle.HasValue)
		{
			return DesktopState.FindWindowByHandle(new IntPtr(target.Handle.Value));
		}
		if (!string.IsNullOrWhiteSpace(target.ProcessName) || !string.IsNullOrWhiteSpace(target.TitleContains))
		{
			return DesktopState.FindWindow(target.ProcessName, target.TitleContains);
		}
		return DesktopState.GetActiveWindow();
	}

	public static ActiveWindowInfo RequireWindow(nint handle)
	{
		return DesktopState.FindWindowByHandle(handle) ?? throw new McpException(-32030, $"Window handle is not valid or no longer exists: {((IntPtr)handle).ToInt64()}");
	}

	public static JsonObject Restore(nint handle)
	{
		ActiveWindowInfo info = RequireWindow(handle);
		bool flag = NativeMethods.IsIconic(handle);
		bool flag2 = NativeMethods.ShowWindow(handle, 9);
		Thread.Sleep(180);
		ActiveWindowInfo activeWindowInfo = RequireWindow(handle);
		return new JsonObject
		{
			["status"] = "restore_attempted",
			["hwnd"] = ((IntPtr)handle).ToInt64(),
			["title"] = activeWindowInfo.Title,
			["processName"] = activeWindowInfo.ProcessName,
			["wasMinimized"] = flag,
			["showWindowResult"] = flag2,
			["isMinimized"] = NativeMethods.IsIconic(handle),
			["before"] = DesktopState.ActiveWindowJson(info),
			["after"] = DesktopState.ActiveWindowJson(activeWindowInfo)
		};
	}

	public static JsonObject Focus(nint handle, int waitMs)
	{
		ForegroundAttempt foregroundAttempt = TryForeground(handle, Math.Clamp(waitMs, 100, 10000), allowRestore: true);
		return new JsonObject
		{
			["status"] = (foregroundAttempt.ForegroundConfirmed ? "focused" : "focus_failed"),
			["hwnd"] = ((IntPtr)handle).ToInt64(),
			["foregroundConfirmed"] = foregroundAttempt.ForegroundConfirmed,
			["setForegroundResult"] = foregroundAttempt.SetForegroundResult,
			["fallbackUsed"] = foregroundAttempt.FallbackUsed,
			["window"] = DesktopState.ActiveWindowJson(foregroundAttempt.Window),
			["activeWindow"] = DesktopState.ActiveWindowJson(DesktopState.GetActiveWindow())
		};
	}

	public static JsonObject BringToFront(nint handle, int waitMs)
	{
		ForegroundAttempt foregroundAttempt = TryForeground(handle, Math.Clamp(waitMs, 100, 10000), allowRestore: true);
		return new JsonObject
		{
			["status"] = (foregroundAttempt.ForegroundConfirmed ? "brought_to_front" : "bring_to_front_failed"),
			["hwnd"] = ((IntPtr)handle).ToInt64(),
			["foregroundConfirmed"] = foregroundAttempt.ForegroundConfirmed,
			["setForegroundResult"] = foregroundAttempt.SetForegroundResult,
			["fallbackUsed"] = foregroundAttempt.FallbackUsed,
			["window"] = DesktopState.ActiveWindowJson(foregroundAttempt.Window),
			["activeWindow"] = DesktopState.ActiveWindowJson(DesktopState.GetActiveWindow())
		};
	}

	public static JsonObject Maximize(nint handle)
	{
		ActiveWindowInfo info = RequireWindow(handle);
		bool flag = NativeMethods.ShowWindow(handle, 3);
		Thread.Sleep(180);
		ActiveWindowInfo info2 = RequireWindow(handle);
		return new JsonObject
		{
			["status"] = "maximize_attempted",
			["hwnd"] = ((IntPtr)handle).ToInt64(),
			["showWindowResult"] = flag,
			["before"] = DesktopState.ActiveWindowJson(info),
			["after"] = DesktopState.ActiveWindowJson(info2)
		};
	}

	public static JsonObject Minimize(nint handle)
	{
		ActiveWindowInfo info = RequireWindow(handle);
		bool flag = NativeMethods.ShowWindow(handle, 6);
		Thread.Sleep(180);
		ActiveWindowInfo info2 = DesktopState.FindWindowByHandle(handle);
		return new JsonObject
		{
			["status"] = "minimize_attempted",
			["hwnd"] = ((IntPtr)handle).ToInt64(),
			["showWindowResult"] = flag,
			["before"] = DesktopState.ActiveWindowJson(info),
			["after"] = DesktopState.ActiveWindowJson(info2),
			["isMinimized"] = NativeMethods.IsIconic(handle)
		};
	}

	public static JsonObject Close(nint handle)
	{
		ActiveWindowInfo info = RequireWindow(handle);
		bool flag = NativeMethods.PostMessage(handle, 16, IntPtr.Zero, IntPtr.Zero);
		Thread.Sleep(250);
		ActiveWindowInfo activeWindowInfo = DesktopState.FindWindowByHandle(handle);
		return new JsonObject
		{
			["status"] = "close_requested",
			["hwnd"] = ((IntPtr)handle).ToInt64(),
			["postMessageResult"] = flag,
			["before"] = DesktopState.ActiveWindowJson(info),
			["stillExists"] = (object)activeWindowInfo != null,
			["after"] = DesktopState.ActiveWindowJson(activeWindowInfo)
		};
	}

	public static JsonObject OpenApp(WindowTarget target, int waitMs)
	{
		ApplicationResolution applicationResolution = ApplicationResolver.Resolve(target);
		if (!applicationResolution.Resolved)
		{
			PopupClassification popupClassification = PopupClassifier.AnalyzeForeground(target);
			JsonObject payload = new JsonObject
			{
				["status"] = "app_resolution_failed",
				["resolution"] = JsonSerializer.SerializeToNode(applicationResolution, ProgramJson.Options),
				["foregroundAnalysis"] = popupClassification.Evidence.DeepClone(),
				["waitMs"] = waitMs
			};
			AuditLog.Write("window.open_app_resolution_failed", payload);
			throw new McpException(-32036, "Application could not be resolved without fabricating an executable name: " + target.Name + target.ProcessName);
		}
		string executable = applicationResolution.Executable;
		Process process = Process.Start(new ProcessStartInfo
		{
			FileName = executable,
			Arguments = target.Arguments,
			UseShellExecute = true
		});
		DateTime dateTime = DateTime.UtcNow.AddMilliseconds(Math.Clamp(waitMs, 500, 30000));
		ActiveWindowInfo activeWindowInfo = null;
		while (DateTime.UtcNow < dateTime)
		{
			process?.Refresh();
			if (process != null && process.MainWindowHandle != IntPtr.Zero)
			{
				activeWindowInfo = DesktopState.FindWindowByHandle(process.MainWindowHandle);
				if ((object)activeWindowInfo != null)
				{
					break;
				}
			}
			activeWindowInfo = Find(new WindowTarget(null, string.IsNullOrWhiteSpace(target.ProcessName) ? applicationResolution.ProcessName : target.ProcessName, target.TitleContains, "", "", ""));
			if ((object)activeWindowInfo != null)
			{
				break;
			}
			PopupClassifier.ThrowIfFatalForeground(target with
			{
				ProcessName = (string.IsNullOrWhiteSpace(target.ProcessName) ? applicationResolution.ProcessName : target.ProcessName)
			}, "open_app_wait_loop");
			Thread.Sleep(100);
		}
		PopupClassification popupClassification2 = PopupClassifier.AnalyzeForeground(target with
		{
			ProcessName = (string.IsNullOrWhiteSpace(target.ProcessName) ? applicationResolution.ProcessName : target.ProcessName)
		});
		if ((object)activeWindowInfo == null && popupClassification2.IsFatal)
		{
			JsonObject jsonObject = PopupClassifier.TerminateAssociatedProcess(popupClassification2);
			JsonObject payload2 = new JsonObject
			{
				["status"] = "FAILURE_STATE_popup_detected",
				["resolution"] = JsonSerializer.SerializeToNode(applicationResolution, ProgramJson.Options),
				["classification"] = popupClassification2.Evidence.DeepClone(),
				["termination"] = jsonObject.DeepClone()
			};
			AuditLog.Write("window.open_app_popup_failure", payload2);
			throw new McpException(-32035, "FAILURE_STATE_popup_detected during app launch: " + popupClassification2.Window?.Title);
		}
		return new JsonObject
		{
			["status"] = (((object)activeWindowInfo == null) ? "app_opened_no_window_detected" : "app_opened"),
			["executable"] = executable,
			["resolutionSource"] = applicationResolution.Source,
			["resolution"] = applicationResolution.Evidence.DeepClone(),
			["processId"] = process?.Id,
			["window"] = DesktopState.ActiveWindowJson(activeWindowInfo),
			["waitMs"] = waitMs
		};
	}

	public static WindowEnsureResult EnsureInteractive(WindowTarget target, int waitMs)
	{
		JsonArray jsonArray = new JsonArray();
		ActiveWindowInfo activeWindowInfo = Find(target);
		if ((object)activeWindowInfo == null)
		{
			if (!CanLaunch(target))
			{
				throw new McpException(-32031, "Target window was not found and no app/name/path was supplied to open it.");
			}
			JsonObject jsonObject = OpenApp(target, waitMs);
			jsonArray.Add(new JsonObject
			{
				["step"] = "open_app",
				["result"] = jsonObject.DeepClone()
			});
			activeWindowInfo = ExtractWindowFromOpenResult(jsonObject) ?? Find(target);
		}
		if ((object)activeWindowInfo == null)
		{
			throw new McpException(-32032, "App launch completed but no foreground-capable window was detected.");
		}
		ActiveWindowInfo activeWindowInfo2 = DesktopState.FindWindowByHandle(activeWindowInfo.Handle) ?? activeWindowInfo;
		bool flag = NativeMethods.IsIconic(activeWindowInfo2.Handle);
		jsonArray.Add(new JsonObject
		{
			["step"] = "found_window",
			["window"] = DesktopState.ActiveWindowJson(activeWindowInfo2),
			["isMinimized"] = flag
		});
		if (flag)
		{
			JsonObject jsonObject2 = Restore(activeWindowInfo2.Handle);
			jsonArray.Add(new JsonObject
			{
				["step"] = "restore",
				["result"] = jsonObject2.DeepClone()
			});
		}
		ForegroundAttempt foregroundAttempt = TryForeground(activeWindowInfo2.Handle, Math.Clamp(waitMs, 500, 30000), allowRestore: true);
		jsonArray.Add(new JsonObject
		{
			["step"] = "foreground",
			["foregroundConfirmed"] = foregroundAttempt.ForegroundConfirmed,
			["setForegroundResult"] = foregroundAttempt.SetForegroundResult,
			["fallbackUsed"] = foregroundAttempt.FallbackUsed,
			["window"] = DesktopState.ActiveWindowJson(foregroundAttempt.Window)
		});
		if (!foregroundAttempt.ForegroundConfirmed)
		{
			PopupClassifier.ThrowIfFatalForeground(target, "ensure_interactive_foreground");
			throw new McpException(-32033, "Unable to bring target window to foreground after recovery attempts: " + activeWindowInfo2.Title);
		}
		ActiveWindowInfo activeWindowInfo3 = DesktopState.FindWindowByHandle(activeWindowInfo2.Handle) ?? activeWindowInfo2;
		InputFocusAttempt inputFocusAttempt = TryFocusInputChild(activeWindowInfo3.Handle, clickIntoDocument: false);
		JsonObject jsonObject3 = new JsonObject
		{
			["step"] = "input_focus",
			["attempted"] = inputFocusAttempt.Attempted,
			["focused"] = inputFocusAttempt.Focused,
			["controlType"] = inputFocusAttempt.ControlType,
			["name"] = inputFocusAttempt.Name,
			["method"] = inputFocusAttempt.Method
		};
		if (inputFocusAttempt.ClickX.HasValue && inputFocusAttempt.ClickY.HasValue)
		{
			jsonObject3["clickX"] = inputFocusAttempt.ClickX.Value;
			jsonObject3["clickY"] = inputFocusAttempt.ClickY.Value;
		}
		jsonArray.Add(jsonObject3);
		Thread.Sleep(80);
		ScreenCaptureResult screenCaptureResult = ScreenCapture.Capture(activeWindowInfo3);
		bool flag2 = screenCaptureResult.Bytes > 1024 && activeWindowInfo3.Rect.Width > 0 && activeWindowInfo3.Rect.Height > 0 && !NativeMethods.IsIconic(activeWindowInfo3.Handle) && NativeMethods.IsWindowVisible(activeWindowInfo3.Handle);
		jsonArray.Add(new JsonObject
		{
			["step"] = "frame_visible",
			["frameVisible"] = flag2,
			["screenshotPath"] = screenCaptureResult.Path,
			["screenshotSha256"] = screenCaptureResult.Sha256,
			["screenshotBytes"] = screenCaptureResult.Bytes,
			["bounds"] = screenCaptureResult.BoundsJson.DeepClone()
		});
		if (!flag2)
		{
			throw new McpException(-32034, "Target window foreground was confirmed, but no visible frame was validated: " + activeWindowInfo3.Title);
		}
		JsonObject payload = new JsonObject
		{
			["status"] = "interactive",
			["hwnd"] = ((IntPtr)activeWindowInfo3.Handle).ToInt64(),
			["title"] = activeWindowInfo3.Title,
			["processName"] = activeWindowInfo3.ProcessName,
			["initialMinimized"] = flag,
			["finalMinimized"] = NativeMethods.IsIconic(activeWindowInfo3.Handle),
			["foregroundConfirmed"] = NativeMethods.GetForegroundWindow() == activeWindowInfo3.Handle,
			["frameVisible"] = flag2,
			["screenshotPath"] = screenCaptureResult.Path,
			["screenshotSha256"] = screenCaptureResult.Sha256,
			["steps"] = jsonArray
		};
		return new WindowEnsureResult(activeWindowInfo3, payload, screenCaptureResult);
	}

	public static InputFocusAttempt PrepareTextInput(nint handle)
	{
		return TryFocusInputChild(handle, clickIntoDocument: true);
	}

	private static InputFocusAttempt TryFocusInputChild(nint handle, bool clickIntoDocument)
	{
		//IL_0076: Unknown result type (might be due to invalid IL or missing references)
		//IL_007b: Unknown result type (might be due to invalid IL or missing references)
		//IL_029b: Unknown result type (might be due to invalid IL or missing references)
		//IL_02a0: Unknown result type (might be due to invalid IL or missing references)
		//IL_02bd: Unknown result type (might be due to invalid IL or missing references)
		//IL_02c2: Unknown result type (might be due to invalid IL or missing references)
		//IL_02ef: Unknown result type (might be due to invalid IL or missing references)
		//IL_02f4: Unknown result type (might be due to invalid IL or missing references)
		//IL_0311: Unknown result type (might be due to invalid IL or missing references)
		//IL_0316: Unknown result type (might be due to invalid IL or missing references)
		//IL_017b: Unknown result type (might be due to invalid IL or missing references)
		try
		{
			AutomationElement automationElement = AutomationElement.FromHandle(handle);
			if (TryFocusedInputInWindow(automationElement, out InputFocusAttempt attempt))
			{
				return attempt;
			}
			OrCondition condition = new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit), new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
			AutomationElementCollection automationElementCollection = automationElement.FindAll(TreeScope.Descendants, condition);
			List<InputCandidate> list = new List<InputCandidate>();
			for (int i = 0; i < automationElementCollection.Count; i++)
			{
				AutomationElement automationElement2 = automationElementCollection[i];
				AutomationElement.AutomationElementInformation current = automationElement2.Current;
				Rect boundingRectangle = current.BoundingRectangle;
				if (current.IsEnabled && !current.IsOffscreen && !(boundingRectangle.Width < 8.0) && !(boundingRectangle.Height < 8.0) && !(boundingRectangle.Left <= -32000.0) && !(boundingRectangle.Top <= -32000.0))
				{
					string controlType = current.ControlType?.ProgrammaticName ?? "";
					double num = boundingRectangle.Width * boundingRectangle.Height;
					double num2 = ((current.ControlType == ControlType.Document) ? 1000000000.0 : 0.0);
					double num3 = ((current.Name ?? "").Equals("Nombre", StringComparison.OrdinalIgnoreCase) ? (-500000000.0) : 0.0);
					list.Add(new InputCandidate(automationElement2, num2 + num + num3, boundingRectangle, controlType, current.Name ?? "", current.IsKeyboardFocusable));
				}
			}
			list.Sort((InputCandidate inputCandidate, InputCandidate right) => right.Score.CompareTo(inputCandidate.Score));
			if (list.Count == 0)
			{
				return new InputFocusAttempt(Attempted: false, Focused: false, "", "", null, null, "none");
			}
			using (List<InputCandidate>.Enumerator enumerator = list.GetEnumerator())
			{
				if (enumerator.MoveNext())
				{
					InputCandidate current2 = enumerator.Current;
					bool flag = false;
					if (current2.KeyboardFocusable)
					{
						try
						{
							current2.Element.SetFocus();
							Thread.Sleep(80);
							flag = true;
						}
						catch
						{
							flag = false;
						}
					}
					int? clickX = null;
					int? clickY = null;
					string method = (flag ? "uia_setfocus" : "candidate_found");
					if (clickIntoDocument && current2.ControlType == ControlType.Document.ProgrammaticName)
					{
						Rect bounds = current2.Bounds;
						double left = bounds.Left;
						bounds = current2.Bounds;
						clickX = (int)Math.Round(left + Math.Min(48.0, Math.Max(12.0, bounds.Width * 0.08)));
						bounds = current2.Bounds;
						double top = bounds.Top;
						bounds = current2.Bounds;
						clickY = (int)Math.Round(top + Math.Min(36.0, Math.Max(12.0, bounds.Height * 0.08)));
						InputController.Click(clickX.Value, clickY.Value, "left", 1);
						Thread.Sleep(100);
						method = (flag ? "uia_setfocus_then_click" : "click_document");
						flag = true;
					}
					return new InputFocusAttempt(Attempted: true, flag, current2.ControlType, current2.Name, clickX, clickY, method);
				}
			}
			return new InputFocusAttempt(Attempted: true, Focused: false, "", "", null, null, "no_focusable_candidate");
		}
		catch
		{
			return new InputFocusAttempt(Attempted: true, Focused: false, "", "", null, null, "exception");
		}
	}

	private static bool TryFocusedInputInWindow(AutomationElement root, out InputFocusAttempt attempt)
	{
		//IL_0070: Unknown result type (might be due to invalid IL or missing references)
		//IL_0075: Unknown result type (might be due to invalid IL or missing references)
		//IL_0078: Unknown result type (might be due to invalid IL or missing references)
		//IL_007d: Unknown result type (might be due to invalid IL or missing references)
		attempt = new InputFocusAttempt(Attempted: false, Focused: false, "", "", null, null, "none");
		try
		{
			AutomationElement focusedElement = AutomationElement.FocusedElement;
			if ((object)focusedElement == null)
			{
				return false;
			}
			AutomationElement.AutomationElementInformation current = focusedElement.Current;
			if (current.ControlType != ControlType.Edit && current.ControlType != ControlType.Document)
			{
				return false;
			}
			Rect boundingRectangle = root.Current.BoundingRectangle;
			Rect boundingRectangle2 = current.BoundingRectangle;
			double num = boundingRectangle2.Left + boundingRectangle2.Width / 2.0;
			double num2 = boundingRectangle2.Top + boundingRectangle2.Height / 2.0;
			if (num < boundingRectangle.Left || num > boundingRectangle.Right || num2 < boundingRectangle.Top || num2 > boundingRectangle.Bottom)
			{
				return false;
			}
			attempt = new InputFocusAttempt(Attempted: true, Focused: true, current.ControlType?.ProgrammaticName ?? "", current.Name ?? "", null, null, "focused_input_preserved");
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static ActiveWindowInfo? ExtractWindowFromOpenResult(JsonObject open)
	{
		if (open["window"] is JsonObject jsonObject && jsonObject["handle"] is JsonValue jsonValue && jsonValue.TryGetValue<long>(out var value))
		{
			return DesktopState.FindWindowByHandle(new IntPtr(value));
		}
		return null;
	}

	private static bool CanLaunch(WindowTarget target)
	{
		if (string.IsNullOrWhiteSpace(target.Path) && string.IsNullOrWhiteSpace(target.Name))
		{
			return !string.IsNullOrWhiteSpace(target.ProcessName);
		}
		return true;
	}

	private static ForegroundAttempt TryForeground(nint handle, int waitMs, bool allowRestore)
	{
		ActiveWindowInfo activeWindowInfo = RequireWindow(handle);
		if (allowRestore)
		{
			NativeMethods.ShowWindow(handle, 9);
			Thread.Sleep(120);
		}
		NativeMethods.AllowSetForegroundWindow(-1);
		NativeMethods.BringWindowToTop(handle);
		bool flag = NativeMethods.SetForegroundWindow(handle);
		bool flag2 = WaitForForeground(handle, Math.Min(waitMs, 800));
		bool fallbackUsed = false;
		if (!flag2)
		{
			fallbackUsed = true;
			AttachAndForeground(handle);
			flag2 = WaitForForeground(handle, Math.Min(waitMs, 1000));
		}
		if (!flag2)
		{
			fallbackUsed = true;
			InputController.Hotkey("alt");
			Thread.Sleep(80);
			NativeMethods.BringWindowToTop(handle);
			flag = NativeMethods.SetForegroundWindow(handle) || flag;
			flag2 = WaitForForeground(handle, Math.Min(waitMs, 1200));
		}
		if (!flag2)
		{
			fallbackUsed = true;
			NativeMethods.SwitchToThisWindow(handle, fAltTab: true);
			flag2 = WaitForForeground(handle, Math.Min(waitMs, 1200));
		}
		activeWindowInfo = DesktopState.FindWindowByHandle(handle) ?? activeWindowInfo;
		return new ForegroundAttempt(activeWindowInfo, flag, flag2, fallbackUsed);
	}

	private static void AttachAndForeground(nint handle)
	{
		uint currentThreadId = NativeMethods.GetCurrentThreadId();
		uint processId;
		uint windowThreadProcessId = NativeMethods.GetWindowThreadProcessId(handle, out processId);
		uint windowThreadProcessId2 = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out processId);
		bool flag = false;
		bool flag2 = false;
		try
		{
			if (windowThreadProcessId != 0 && windowThreadProcessId != currentThreadId)
			{
				flag = NativeMethods.AttachThreadInput(currentThreadId, windowThreadProcessId, fAttach: true);
			}
			if (windowThreadProcessId2 != 0 && windowThreadProcessId2 != currentThreadId && windowThreadProcessId2 != windowThreadProcessId)
			{
				flag2 = NativeMethods.AttachThreadInput(currentThreadId, windowThreadProcessId2, fAttach: true);
			}
			NativeMethods.BringWindowToTop(handle);
			NativeMethods.SetForegroundWindow(handle);
		}
		finally
		{
			if (flag2)
			{
				NativeMethods.AttachThreadInput(currentThreadId, windowThreadProcessId2, fAttach: false);
			}
			if (flag)
			{
				NativeMethods.AttachThreadInput(currentThreadId, windowThreadProcessId, fAttach: false);
			}
		}
	}

	private static bool WaitForForeground(nint handle, int waitMs)
	{
		DateTime dateTime = DateTime.UtcNow.AddMilliseconds(Math.Max(50, waitMs));
		do
		{
			if (NativeMethods.GetForegroundWindow() == handle)
			{
				return true;
			}
			Thread.Sleep(50);
		}
		while (DateTime.UtcNow < dateTime);
		return NativeMethods.GetForegroundWindow() == handle;
	}
}
