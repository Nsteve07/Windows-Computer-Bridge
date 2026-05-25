using System;
using System.Text.Json.Nodes;

namespace WindowsComputerBridge;

internal static class ObserverManager
{
	private static nint _hookHandle = IntPtr.Zero;
	private static NativeMethods.WinEventDelegate _hookDelegate = new NativeMethods.WinEventDelegate(WinEventProc);

	public static void StartObserving()
	{
		if (_hookHandle == IntPtr.Zero)
		{
			// EVENT_SYSTEM_FOREGROUND = 3
			_hookHandle = NativeMethods.SetWinEventHook(3, 3, IntPtr.Zero, _hookDelegate, 0, 0, 0);
		}
	}

	public static void StopObserving()
	{
		if (_hookHandle != IntPtr.Zero)
		{
			NativeMethods.UnhookWinEvent(_hookHandle);
			_hookHandle = IntPtr.Zero;
		}
	}

	private static void WinEventProc(nint hWinEventHook, uint eventType, nint hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
	{
		// Notify when the active window changes
		if (eventType == 3) // EVENT_SYSTEM_FOREGROUND
		{
			var windowInfo = DesktopState.GetActiveWindow();
			if (windowInfo != null && windowInfo.Handle == hwnd)
			{
				AuditLog.Write("system.foreground_changed", new
				{
					hwnd = hwnd.ToInt64(),
					processName = windowInfo.ProcessName,
					title = windowInfo.Title
				});
			}
		}
	}
}
