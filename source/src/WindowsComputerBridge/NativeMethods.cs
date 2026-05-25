using System;
using System.Runtime.InteropServices;
using System.Text;

namespace WindowsComputerBridge;

internal static class NativeMethods
{
	public delegate nint LowLevelHookProc(int nCode, nint wParam, nint lParam);

	public delegate bool EnumWindowsProc(nint hWnd, nint lParam);

	public struct Rect
	{
		public int Left;

		public int Top;

		public int Right;

		public int Bottom;

		public int Width => Right - Left;

		public int Height => Bottom - Top;
	}

	public struct Msg
	{
		public nint HWnd;

		public uint Message;

		public nint WParam;

		public nint LParam;

		public uint Time;

		public PointStruct Pt;
	}

	public struct PointStruct
	{
		public int X;

		public int Y;
	}

	public struct KeyboardHookStruct
	{
		public uint VkCode;

		public uint ScanCode;

		public uint Flags;

		public uint Time;

		public nint ExtraInfo;
	}

	public struct MouseHookStruct
	{
		public PointStruct Pt;

		public uint MouseData;

		public uint Flags;

		public uint Time;

		public nint ExtraInfo;
	}

	public struct Input
	{
		public uint Type;

		public InputUnion Union;

		public static Input Mouse(int dx, int dy, int mouseData, uint flags)
		{
			return new Input
			{
				Type = 0u,
				Union = new InputUnion
				{
					MouseInput = new MouseInput
					{
						Dx = dx,
						Dy = dy,
						MouseData = mouseData,
						DwFlags = flags,
						Time = 0u,
						DwExtraInfo = BridgeInputExtraInfo
					}
				}
			};
		}

		public static Input Keyboard(ushort virtualKey, char scan, uint flags)
		{
			return new Input
			{
				Type = 1u,
				Union = new InputUnion
				{
					KeyboardInput = new KeyboardInput
					{
						WVk = virtualKey,
						WScan = scan,
						DwFlags = flags,
						Time = 0u,
						DwExtraInfo = BridgeInputExtraInfo
					}
				}
			};
		}
	}

	[StructLayout(LayoutKind.Explicit)]
	public struct InputUnion
	{
		[FieldOffset(0)]
		public MouseInput MouseInput;

		[FieldOffset(0)]
		public KeyboardInput KeyboardInput;
	}

	public struct MouseInput
	{
		public int Dx;

		public int Dy;

		public int MouseData;

		public uint DwFlags;

		public uint Time;

		public nint DwExtraInfo;
	}

	public struct KeyboardInput
	{
		public ushort WVk;

		public char WScan;

		public uint DwFlags;

		public uint Time;

		public nint DwExtraInfo;
	}

	private static readonly nint DpiAwarenessContextPerMonitorAwareV2 = new IntPtr(-4);

	public static readonly nint DpiAwarenessContextUnaware = new IntPtr(-1);

	public static readonly nint BridgeInputExtraInfo = unchecked((nint)6287942481758539860L);

	public const uint InputMouse = 0u;

	public const uint InputKeyboard = 1u;

	public const uint MouseEventLeftDown = 2u;

	public const uint MouseEventLeftUp = 4u;

	public const uint MouseEventRightDown = 8u;

	public const uint MouseEventRightUp = 16u;

	public const uint MouseEventMiddleDown = 32u;

	public const uint MouseEventMiddleUp = 64u;

	public const uint MouseEventWheel = 2048u;

	public const uint MouseEventMove = 1u;

	public const uint MouseEventAbsolute = 32768u;

	public const uint MouseEventVirtualDesk = 16384u;

	public const int WmMouseMove = 512;

	public const int WmLButtonDown = 513;

	public const int WmLButtonUp = 514;

	public const int WmRButtonDown = 516;

	public const int WmRButtonUp = 517;

	public const int WmMButtonDown = 519;

	public const int WmMButtonUp = 520;

	public const int MkLButton = 1;

	public const int MkRButton = 2;

	public const int MkMButton = 16;

	public const uint KeyboardEventExtendedKey = 1u;

	public const uint KeyboardEventKeyUp = 2u;

	public const uint KeyboardEventUnicode = 4u;

	public const uint KeyboardEventScancode = 8u;

	public const uint MapvkVkToVsc = 0u;

	public const int SwMinimize = 6;

	public const int SwRestore = 9;

	public const int SwMaximize = 3;

	public const int WmClose = 16;

	public const int WmQuit = 18;

	public const int WhKeyboardLl = 13;

	public const int WhMouseLl = 14;

	public const int AsfwAny = -1;

	public const int SmXVirtualScreen = 76;

	public const int SmYVirtualScreen = 77;

	public const int SmCxVirtualScreen = 78;

	public const int SmCyVirtualScreen = 79;

	public static void EnableDpiAwareness()
	{
		try
		{
			if (SetProcessDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2))
			{
				return;
			}
		}
		catch
		{
		}
		try
		{
			SetProcessDPIAware();
		}
		catch
		{
		}
	}

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool SetProcessDpiAwarenessContext(nint dpiContext);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern nint SetThreadDpiAwarenessContext(nint dpiContext);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool SetProcessDPIAware();

	[DllImport("user32.dll")]
	public static extern nint GetForegroundWindow();

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

	[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	public static extern int GetWindowText(nint hWnd, StringBuilder lpString, int nMaxCount);

	[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	public static extern int GetClassName(nint hWnd, StringBuilder lpClassName, int nMaxCount);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool GetWindowRect(nint hwnd, ref Rect rectangle);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool IsWindow(nint hWnd);

	[DllImport("user32.dll")]
	public static extern bool IsWindowVisible(nint hWnd);

	[DllImport("user32.dll")]
	public static extern bool IsIconic(nint hWnd);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool PrintWindow(nint hwnd, nint hdcBlt, uint nFlags);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool SetCursorPos(int x, int y);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern nint WindowFromPoint(PointStruct point);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool ScreenToClient(nint hWnd, ref PointStruct lpPoint);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern nint SendMessage(nint hWnd, int msg, nint wParam, nint lParam);

	[DllImport("user32.dll")]
	public static extern int GetSystemMetrics(int nIndex);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern bool GetCursorPos(out PointStruct lpPoint);

	public static PointStruct GetCursorPosition()
	{
		if (!GetCursorPos(out var lpPoint))
		{
			return new PointStruct
			{
				X = int.MinValue,
				Y = int.MinValue
			};
		}
		return lpPoint;
	}

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool SetForegroundWindow(nint hWnd);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool BringWindowToTop(nint hWnd);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool AllowSetForegroundWindow(int dwProcessId);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

	[DllImport("kernel32.dll")]
	public static extern uint GetCurrentThreadId();

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	public static extern nint GetModuleHandle(string? lpModuleName);

	[DllImport("user32.dll")]
	public static extern void SwitchToThisWindow(nint hWnd, bool fAltTab);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool ShowWindow(nint hWnd, int nCmdShow);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool PostMessage(nint hWnd, int msg, nint wParam, nint lParam);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool PostThreadMessage(uint idThread, int msg, nint wParam, nint lParam);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern nint SetWindowsHookEx(int idHook, LowLevelHookProc lpfn, nint hMod, uint dwThreadId);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool UnhookWindowsHookEx(nint hhk);

	[DllImport("user32.dll")]
	public static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern int GetMessage(out Msg lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

	[DllImport("user32.dll")]
	public static extern bool TranslateMessage(ref Msg lpMsg);

	[DllImport("user32.dll")]
	public static extern nint DispatchMessage(ref Msg lpMsg);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern uint SendInput(uint nInputs, Input[] pInputs, int cbSize);

	[DllImport("user32.dll", EntryPoint = "mouse_event")]
	public static extern void MouseEvent(uint dwFlags, uint dx, uint dy, uint dwData, nint dwExtraInfo);

	[DllImport("user32.dll")]
	public static extern uint MapVirtualKey(uint uCode, uint uMapType);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool PhysicalToLogicalPointForPerMonitorDPI(nint hWnd, ref PointStruct lpPoint);

	public delegate void WinEventDelegate(nint hWinEventHook, uint eventType, nint hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

	[DllImport("user32.dll")]
	public static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

	[DllImport("user32.dll")]
	public static extern bool UnhookWinEvent(nint hWinEventHook);

	[DllImport("user32.dll")]
	public static extern bool InitializeTouchInjection(uint maxCount, uint dwMode);

	[DllImport("user32.dll", SetLastError = true)]
	public static extern bool InjectTouchInput(uint count, [MarshalAs(UnmanagedType.LPArray), In] POINTER_TOUCH_INFO[] contacts);

	public enum POINTER_FLAGS
	{
		NONE = 0x00000000,
		NEW = 0x00000001,
		INRANGE = 0x00000002,
		INCONTACT = 0x00000004,
		FIRSTBUTTON = 0x00000010,
		SECONDBUTTON = 0x00000020,
		THIRDBUTTON = 0x00000040,
		FOURTHBUTTON = 0x00000080,
		FIFTHBUTTON = 0x00000100,
		PRIMARY = 0x00002000,
		CONFIDENCE = 0x00004000,
		CANCELED = 0x00008000,
		DOWN = 0x00010000,
		UPDATE = 0x00020000,
		UP = 0x00040000,
		WHEEL = 0x00080000,
		HWHEEL = 0x00100000,
		CAPTURECHANGED = 0x00200000
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct POINTER_INFO
	{
		public int pointerType;
		public uint pointerId;
		public uint frameId;
		public POINTER_FLAGS pointerFlags;
		public nint sourceDevice;
		public nint hwndTarget;
		public PointStruct ptPixelLocation;
		public PointStruct ptHimetricLocation;
		public PointStruct ptPixelLocationRaw;
		public PointStruct ptHimetricLocationRaw;
		public uint dwTime;
		public uint historyCount;
		public int InputData;
		public uint dwKeyStates;
		public ulong PerformanceCount;
		public int ButtonChangeType;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct POINTER_TOUCH_INFO
	{
		public POINTER_INFO pointerInfo;
		public uint touchFlags;
		public uint touchMask;
		public Rect rcContact;
		public Rect rcContactRaw;
		public uint orientation;
		public uint pressure;
	}
}
