using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace WindowsComputerBridge;

internal sealed class HumanInputMonitor : IDisposable
{
	private const uint InjectedKeyboardFlag = 16u;

	private const uint InjectedMouseFlag = 1u;

	private const double MouseMoveInterruptionThresholdPx = 5.0;

	private static long suppressBridgeInputUntilTicks;

	private static readonly object BridgeMouseGate = new object();

	private static int lastBridgeMouseX = int.MinValue;

	private static int lastBridgeMouseY = int.MinValue;

	private readonly bool enabled;

	private readonly ManualResetEventSlim ready = new ManualResetEventSlim(initialState: false);

	private NativeMethods.LowLevelHookProc? keyboardProc;

	private NativeMethods.LowLevelHookProc? mouseProc;

	private nint keyboardHook;

	private nint mouseHook;

	private Thread? thread;

	private uint hookThreadId;

	private volatile bool disposed;

	private int humanInputCount;

	private string lastKind = "";

	private string firstHumanInputUtc = "";

	private string lastHumanInputUtc = "";

	public bool HumanInputDetected => humanInputCount > 0;

	public int HumanInputCount => humanInputCount;

	public string LastKind => lastKind;

	public string FirstHumanInputUtc => firstHumanInputUtc;

	public string LastHumanInputUtc => lastHumanInputUtc;

	private HumanInputMonitor(bool enabled)
	{
		this.enabled = enabled;
		if (!enabled)
		{
			ready.Set();
			return;
		}
		thread = new Thread(RunMessageLoop)
		{
			IsBackground = true,
			Name = "WCB human input monitor"
		};
		thread.SetApartmentState(ApartmentState.STA);
		thread.Start();
		ready.Wait(TimeSpan.FromSeconds(2L));
	}

	public static HumanInputMonitor Start(bool enabled)
	{
		return new HumanInputMonitor(enabled);
	}

	public static void NoteBridgeMousePosition(int x, int y)
	{
		lock (BridgeMouseGate)
		{
			lastBridgeMouseX = x;
			lastBridgeMouseY = y;
		}
	}

	public static void SuppressBridgeInputFor(int milliseconds)
	{
		long ticks = DateTime.UtcNow.AddMilliseconds(Math.Clamp(milliseconds, 0, 2000)).Ticks;
		long num = Interlocked.Read(in suppressBridgeInputUntilTicks);
		while (ticks > num)
		{
			long num2 = Interlocked.CompareExchange(ref suppressBridgeInputUntilTicks, ticks, num);
			if (num2 != num)
			{
				num = num2;
				continue;
			}
			break;
		}
	}

	public void Dispose()
	{
		disposed = true;
		if (!enabled || thread == null)
		{
			ready.Dispose();
			return;
		}
		if (hookThreadId != 0)
		{
			NativeMethods.PostThreadMessage(hookThreadId, 18, IntPtr.Zero, IntPtr.Zero);
		}
		if (thread.IsAlive)
		{
			thread.Join(TimeSpan.FromSeconds(1L));
		}
		ready.Dispose();
	}

	private void RunMessageLoop()
	{
		hookThreadId = NativeMethods.GetCurrentThreadId();
		keyboardProc = KeyboardCallback;
		mouseProc = MouseCallback;
		nint moduleHandle = NativeMethods.GetModuleHandle(null);
		keyboardHook = NativeMethods.SetWindowsHookEx(13, keyboardProc, moduleHandle, 0u);
		mouseHook = NativeMethods.SetWindowsHookEx(14, mouseProc, moduleHandle, 0u);
		ready.Set();
		NativeMethods.Msg lpMsg;
		while (!disposed && NativeMethods.GetMessage(out lpMsg, IntPtr.Zero, 0u, 0u) > 0)
		{
			NativeMethods.TranslateMessage(ref lpMsg);
			NativeMethods.DispatchMessage(ref lpMsg);
		}
		if (keyboardHook != IntPtr.Zero)
		{
			NativeMethods.UnhookWindowsHookEx(keyboardHook);
		}
		if (mouseHook != IntPtr.Zero)
		{
			NativeMethods.UnhookWindowsHookEx(mouseHook);
		}
	}

	private nint KeyboardCallback(int nCode, nint wParam, nint lParam)
	{
		if (nCode >= 0)
		{
			NativeMethods.KeyboardHookStruct keyboardHookStruct = Marshal.PtrToStructure<NativeMethods.KeyboardHookStruct>(lParam);
			if ((keyboardHookStruct.Flags & 0x10) == 0 && keyboardHookStruct.ExtraInfo != NativeMethods.BridgeInputExtraInfo && !IsBridgeInputSuppressed())
			{
				MarkHumanInput("keyboard");
			}
		}
		return NativeMethods.CallNextHookEx(keyboardHook, nCode, wParam, lParam);
	}

	private nint MouseCallback(int nCode, nint wParam, nint lParam)
	{
		if (nCode >= 0)
		{
			long num = ((IntPtr)wParam).ToInt64();
			NativeMethods.MouseHookStruct mouseHookStruct = Marshal.PtrToStructure<NativeMethods.MouseHookStruct>(lParam);
			if ((mouseHookStruct.Flags & 1) == 0 && mouseHookStruct.ExtraInfo != NativeMethods.BridgeInputExtraInfo && !IsBridgeInputSuppressed())
			{
				if (num == 512)
				{
					if (MouseMoveExceededThreshold(mouseHookStruct.Pt, out var delta))
					{
						MarkHumanInput($"mouse_move_delta_{delta:F2}px");
					}
				}
				else
				{
					MarkHumanInput("mouse");
				}
			}
		}
		return NativeMethods.CallNextHookEx(mouseHook, nCode, wParam, lParam);
	}

	private static bool MouseMoveExceededThreshold(NativeMethods.PointStruct point, out double delta)
	{
		lock (BridgeMouseGate)
		{
			if (lastBridgeMouseX == int.MinValue || lastBridgeMouseY == int.MinValue)
			{
				lastBridgeMouseX = point.X;
				lastBridgeMouseY = point.Y;
				delta = 0.0;
				return false;
			}
			double num = (double)point.X - (double)lastBridgeMouseX;
			double num2 = (double)point.Y - (double)lastBridgeMouseY;
			delta = Math.Sqrt(num * num + num2 * num2);
			if (delta <= 5.0)
			{
				return false;
			}
			lastBridgeMouseX = point.X;
			lastBridgeMouseY = point.Y;
			return true;
		}
	}

	private void MarkHumanInput(string kind)
	{
		lastKind = kind;
		string text = DateTime.UtcNow.ToString("o");
		if (string.IsNullOrWhiteSpace(firstHumanInputUtc))
		{
			firstHumanInputUtc = text;
		}
		lastHumanInputUtc = text;
		Interlocked.Increment(ref humanInputCount);
	}

	private static bool IsBridgeInputSuppressed()
	{
		return DateTime.UtcNow.Ticks <= Interlocked.Read(in suppressBridgeInputUntilTicks);
	}
}
