using System;
using System.Text.Json.Nodes;
using System.Threading;

namespace WindowsComputerBridge;

internal static class StateReconciler
{
	public const int HumanInterruptionCooldownMs = 3000;

	public static AutopilotStateSnapshot Capture(WindowTarget target)
	{
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		ActiveWindowInfo activeWindowInfo = WindowController.Find(target);
		ScreenCaptureResult screenCaptureResult = ScreenCapture.Capture(activeWindowInfo ?? activeWindow);
		JsonObject evidence = new JsonObject
		{
			["activeWindow"] = DesktopState.ActiveWindowJson(activeWindow),
			["targetWindow"] = DesktopState.ActiveWindowJson(activeWindowInfo),
			["screenshotPath"] = screenCaptureResult.Path,
			["screenshotSha256"] = screenCaptureResult.Sha256,
			["screenshotBytes"] = screenCaptureResult.Bytes
		};
		return new AutopilotStateSnapshot(DateTime.UtcNow.ToString("o"), activeWindow, activeWindowInfo, screenCaptureResult.Path, screenCaptureResult.Sha256, evidence);
	}

	public static ReconciliationResult YieldAndRecover(WindowTarget target, long? fallbackHandle, int waitMs, AutopilotStateSnapshot expected)
	{
		Thread.Sleep(3000);
		AutopilotStateSnapshot autopilotStateSnapshot = Capture(target);
		JsonObject jsonObject = Diff(expected, autopilotStateSnapshot);
		WindowTarget windowTarget = ((!target.Handle.HasValue && fallbackHandle.HasValue) ? target with
		{
			Handle = fallbackHandle
		} : target);
		if ((object)autopilotStateSnapshot.TargetWindow == null && !string.IsNullOrWhiteSpace(windowTarget.Name))
		{
			WindowController.OpenApp(windowTarget, waitMs);
		}
		WindowEnsureResult windowEnsureResult = WindowController.EnsureInteractive(windowTarget, waitMs);
		AutopilotStateSnapshot autopilotStateSnapshot2 = Capture(windowTarget with
		{
			Handle = ((IntPtr)windowEnsureResult.Window.Handle).ToInt64()
		});
		JsonObject payload = new JsonObject
		{
			["state"] = "YieldPaused",
			["cooldownMs"] = 3000,
			["expected"] = expected.Evidence.DeepClone(),
			["actualBeforeRecovery"] = autopilotStateSnapshot.Evidence.DeepClone(),
			["actualAfterRecovery"] = autopilotStateSnapshot2.Evidence.DeepClone(),
			["stateDiff"] = jsonObject.DeepClone(),
			["recovery"] = windowEnsureResult.Payload.DeepClone()
		};
		AuditLog.Write("autopilot.state_reconciliation", payload);
		return new ReconciliationResult(payload, windowEnsureResult);
	}

	private static JsonObject Diff(AutopilotStateSnapshot expected, AutopilotStateSnapshot actual)
	{
		ActiveWindowInfo targetWindow = expected.TargetWindow;
		ActiveWindowInfo targetWindow2 = actual.TargetWindow;
		bool flag = (object)targetWindow != null && (object)targetWindow2 == null;
		bool flag2 = (object)targetWindow != null && (object)targetWindow2 != null && targetWindow.Handle != targetWindow2.Handle;
		bool flag3 = (object)targetWindow2 != null && NativeMethods.IsIconic(targetWindow2.Handle);
		bool flag4 = expected.ActiveWindow?.Handle != actual.ActiveWindow?.Handle;
		return new JsonObject
		{
			["equal"] = !flag && !flag2 && !flag3 && !flag4,
			["targetMissing"] = flag,
			["handleChanged"] = flag2,
			["targetMinimized"] = flag3,
			["foregroundChanged"] = flag4,
			["expectedActive"] = DesktopState.ActiveWindowJson(expected.ActiveWindow),
			["actualActive"] = DesktopState.ActiveWindowJson(actual.ActiveWindow),
			["expectedTarget"] = DesktopState.ActiveWindowJson(targetWindow),
			["actualTarget"] = DesktopState.ActiveWindowJson(targetWindow2)
		};
	}
}
