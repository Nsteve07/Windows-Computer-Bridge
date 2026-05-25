using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace WindowsComputerBridge;

internal static class DesktopState
{
	public static ActiveWindowInfo? GetActiveWindow()
	{
		nint foregroundWindow = NativeMethods.GetForegroundWindow();
		if (foregroundWindow == IntPtr.Zero)
		{
			return null;
		}
		StringBuilder stringBuilder = new StringBuilder(512);
		NativeMethods.GetWindowText(foregroundWindow, stringBuilder, stringBuilder.Capacity);
		StringBuilder stringBuilder2 = new StringBuilder(256);
		NativeMethods.GetClassName(foregroundWindow, stringBuilder2, stringBuilder2.Capacity);
		NativeMethods.GetWindowThreadProcessId(foregroundWindow, out var processId);
		NativeMethods.Rect rectangle = default(NativeMethods.Rect);
		NativeMethods.GetWindowRect(foregroundWindow, ref rectangle);
		string text = "";
		try
		{
			text = Process.GetProcessById((int)processId).ProcessName;
		}
		catch
		{
			text = "";
		}
		return new ActiveWindowInfo(stringBuilder.ToString(), text, (int)processId, foregroundWindow, stringBuilder2.ToString(), rectangle);
	}

	public static ActiveWindowInfo? FindWindowByHandle(nint handle)
	{
		if (handle == IntPtr.Zero || !NativeMethods.IsWindow(handle))
		{
			return null;
		}
		return WindowInfoFromHandle(handle);
	}

	public static List<ActiveWindowInfo> ListWindows(string processName, string titleContains)
	{
		string normalizedProcessName = NormalizeProcessName(processName);
		return (from x in Process.GetProcesses().Select(delegate(Process process)
			{
				try
				{
					if (process.MainWindowHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(process.MainWindowTitle))
					{
						return (ActiveWindowInfo)null;
					}
					if (!string.IsNullOrWhiteSpace(normalizedProcessName) && !process.ProcessName.Equals(normalizedProcessName, StringComparison.OrdinalIgnoreCase))
					{
						return (ActiveWindowInfo)null;
					}
					if (!string.IsNullOrWhiteSpace(titleContains) && !process.MainWindowTitle.Contains(titleContains, StringComparison.OrdinalIgnoreCase))
					{
						return (ActiveWindowInfo)null;
					}
					return WindowInfoFromHandle(process.MainWindowHandle);
				}
				catch
				{
					return (ActiveWindowInfo)null;
				}
			})
			where (object)x != null
			select x).Cast<ActiveWindowInfo>().OrderBy<ActiveWindowInfo, string>((ActiveWindowInfo x) => x.ProcessName, StringComparer.OrdinalIgnoreCase).ThenBy<ActiveWindowInfo, string>((ActiveWindowInfo x) => x.Title, StringComparer.OrdinalIgnoreCase)
			.ToList();
	}

	public static List<ActiveWindowInfo> ListTopLevelWindows(string processName, string titleContains)
	{
		string normalizedProcessName = NormalizeProcessName(processName);
		List<nint> handles = new List<nint>();
		NativeMethods.EnumWindows(delegate(nint hwnd, nint _)
		{
			if (hwnd != IntPtr.Zero && NativeMethods.IsWindow(hwnd) && NativeMethods.IsWindowVisible(hwnd))
			{
				handles.Add(hwnd);
			}
			return true;
		}, IntPtr.Zero);
		return (from ActiveWindowInfo x in from x in handles.Select(WindowInfoFromHandle)
				where (object)x != null
				select x
			where string.IsNullOrWhiteSpace(normalizedProcessName) || x.ProcessName.Equals(normalizedProcessName, StringComparison.OrdinalIgnoreCase)
			where string.IsNullOrWhiteSpace(titleContains) || x.Title.Contains(titleContains, StringComparison.OrdinalIgnoreCase)
			where x.Handle != IntPtr.Zero && x.Rect.Width > 0 && x.Rect.Height > 0
			group x by x.Handle into g
			select g.First()).ToList();
	}

	public static ActiveWindowInfo? FindWindow(string processName, string titleContains)
	{
		string value = NormalizeProcessName(processName);
		foreach (Process item in Process.GetProcesses().OrderByDescending(delegate(Process p)
		{
			try
			{
				return p.StartTime;
			}
			catch
			{
				return DateTime.MinValue;
			}
		}))
		{
			try
			{
				if (item.MainWindowHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(item.MainWindowTitle) || (!string.IsNullOrWhiteSpace(value) && !item.ProcessName.Equals(value, StringComparison.OrdinalIgnoreCase)) || (!string.IsNullOrWhiteSpace(titleContains) && !item.MainWindowTitle.Contains(titleContains, StringComparison.OrdinalIgnoreCase)))
				{
					continue;
				}
				NativeMethods.Rect rectangle = default(NativeMethods.Rect);
				NativeMethods.GetWindowRect(item.MainWindowHandle, ref rectangle);
				return WindowInfoFromHandle(item.MainWindowHandle);
			}
			catch
			{
			}
		}
		return null;
	}

	private static ActiveWindowInfo? WindowInfoFromHandle(nint handle)
	{
		StringBuilder stringBuilder = new StringBuilder(512);
		NativeMethods.GetWindowText(handle, stringBuilder, stringBuilder.Capacity);
		StringBuilder stringBuilder2 = new StringBuilder(256);
		NativeMethods.GetClassName(handle, stringBuilder2, stringBuilder2.Capacity);
		NativeMethods.GetWindowThreadProcessId(handle, out var processId);
		NativeMethods.Rect rectangle = default(NativeMethods.Rect);
		NativeMethods.GetWindowRect(handle, ref rectangle);
		string text = "";
		try
		{
			text = Process.GetProcessById((int)processId).ProcessName;
		}
		catch
		{
			text = "";
		}
		return new ActiveWindowInfo(stringBuilder.ToString(), text, (int)processId, handle, stringBuilder2.ToString(), rectangle);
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

	public static JsonObject? ActiveWindowJson(ActiveWindowInfo? info)
	{
		if ((object)info == null)
		{
			return null;
		}
		return new JsonObject
		{
			["title"] = info.Title,
			["processName"] = info.ProcessName,
			["processId"] = info.ProcessId,
			["handle"] = ((IntPtr)info.Handle).ToInt64(),
			["hwnd"] = ((IntPtr)info.Handle).ToInt64(),
			["className"] = info.ClassName,
			["isForeground"] = NativeMethods.GetForegroundWindow() == info.Handle,
			["isMinimized"] = NativeMethods.IsIconic(info.Handle),
			["isVisible"] = NativeMethods.IsWindowVisible(info.Handle),
			["bounds"] = new JsonObject
			{
				["left"] = info.Rect.Left,
				["top"] = info.Rect.Top,
				["width"] = info.Rect.Width,
				["height"] = info.Rect.Height
			}
		};
	}
}
