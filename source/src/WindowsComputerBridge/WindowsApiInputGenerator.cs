using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows.Forms;

namespace WindowsComputerBridge;

internal sealed class WindowsApiInputGenerator : IInputGenerator
{
	private static readonly Dictionary<string, ushort> VirtualKeys = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
	{
		["ctrl"] = 17,
		["control"] = 17,
		["shift"] = 16,
		["alt"] = 18,
		["win"] = 91,
		["windows"] = 91,
		["enter"] = 13,
		["return"] = 13,
		["esc"] = 27,
		["escape"] = 27,
		["tab"] = 9,
		["space"] = 32,
		["backspace"] = 8,
		["delete"] = 46,
		["del"] = 46,
		["home"] = 36,
		["end"] = 35,
		["pageup"] = 33,
		["pagedown"] = 34,
		["up"] = 38,
		["down"] = 40,
		["left"] = 37,
		["right"] = 39,
		["f1"] = 112,
		["f2"] = 113,
		["f3"] = 114,
		["f4"] = 115,
		["f5"] = 116,
		["f6"] = 117,
		["f7"] = 118,
		["f8"] = 119,
		["f9"] = 120,
		["f10"] = 121,
		["f11"] = 122,
		["f12"] = 123
	};

	public JsonObject Click(int x, int y, string button, int clicks, string backend = "sendinput_absolute", nint? targetHwnd = null)
	{
		(uint, uint) tuple = ((button == "right") ? (8u, 16u) : ((!(button == "middle")) ? (2u, 4u) : (32u, 64u)));
		(uint, uint) tuple2 = tuple;
		uint item = tuple2.Item1;
		uint item2 = tuple2.Item2;
		NativeMethods.PointStruct cursorPosition = NativeMethods.GetCursorPosition();
		Rectangle virtualScreenBounds = GetVirtualScreenBounds();
		if (targetHwnd.HasValue || backend == "hwndmessage" || backend == "window_message" || backend == "windowmessage" || backend == "hwnd_message")
		{
			backend = "window_message";
		}
		JsonObject jsonObject = new JsonObject { ["completed"] = true };
		bool flag = true;
		bool flag2 = false;
		bool flag3 = false;
		NativeMethods.PointStruct cursorPosition3 = cursorPosition;
		if (backend != "window_message")
		{
			jsonObject = MoveCursorBezier(cursorPosition.X, cursorPosition.Y, x, y);
			flag = jsonObject["completed"]?.GetValue<bool>() ?? false;
			if (!flag)
			{
				HumanInputMonitor.SuppressBridgeInputFor(350);
				flag3 = NativeMethods.SetCursorPos(x, y);
				if (flag3)
				{
					HumanInputMonitor.NoteBridgeMousePosition(x, y);
					Thread.Sleep(70);
					NativeMethods.PointStruct cursorPosition2 = NativeMethods.GetCursorPosition();
					flag = Math.Abs(cursorPosition2.X - x) <= 2 && Math.Abs(cursorPosition2.Y - y) <= 2;
				}
				flag2 = true;
			}
			cursorPosition3 = NativeMethods.GetCursorPosition();
		}
		JsonArray jsonArray = new JsonArray();
		for (int i = 0; i < clicks; i++)
		{
			string text = backend.Trim().ToLowerInvariant();
			uint num;
			uint num2;
			uint num3;
			switch (text)
			{
			case "mouse_event":
			case "mouseevent":
				num = 0u;
				num2 = SendMouseEvent(item);
				Thread.Sleep(120);
				num3 = SendMouseEvent(item2);
				Thread.Sleep(120);
				break;
			case "hwndmessage":
			case "window_message":
			case "windowmessage":
			case "hwnd_message":
			{
				num = 0u;
				(nint, NativeMethods.PointStruct, nint, nint, bool, bool) tuple3 = SendWindowMessageClick(x, y, button, targetHwnd);
				num2 = (tuple3.Item5 ? 1u : 0u);
				num3 = (tuple3.Item6 ? 1u : 0u);
				Thread.Sleep(160);
				text = "window_message";
				jsonArray.Add(new JsonObject
				{
					["clickIndex"] = i + 1,
					["backend"] = text,
					["moveSendInputCount"] = num,
					["downSendInputCount"] = num2,
					["upSendInputCount"] = num3,
					["targetHwnd"] = ((IntPtr)tuple3.Item1).ToInt64(),
					["clientX"] = tuple3.Item2.X,
					["clientY"] = tuple3.Item2.Y,
					["windowMessageDownResult"] = ((IntPtr)tuple3.Item3).ToInt64(),
					["windowMessageUpResult"] = ((IntPtr)tuple3.Item4).ToInt64()
				});
				continue;
			}
			case "sendinput_relative":
			case "relative":
			case "setcursorpos_sendinput_button":
				num = 0u;
				num2 = SendMouse(item);
				Thread.Sleep(120);
				num3 = SendMouse(item2);
				Thread.Sleep(120);
				text = "setcursorpos_sendinput_button";
				break;
			default:
				if (flag2 && flag)
				{
					num = 0u;
					num2 = SendMouse(item);
					Thread.Sleep(120);
					num3 = SendMouse(item2);
					Thread.Sleep(120);
					text = "setcursorpos_sendinput_button";
				}
				else
				{
					num = SendMouseAbsolute(x, y, 1u);
					Thread.Sleep(35);
					num2 = SendMouseAbsolute(x, y, 1 | item);
					Thread.Sleep(120);
					num3 = SendMouseAbsolute(x, y, 1 | item2);
					Thread.Sleep(120);
					text = "sendinput_absolute";
				}
				break;
			}
			jsonArray.Add(new JsonObject
			{
				["clickIndex"] = i + 1,
				["backend"] = text,
				["moveSendInputCount"] = num,
				["downSendInputCount"] = num2,
				["upSendInputCount"] = num3
			});
		}
		NativeMethods.PointStruct cursorPosition4 = NativeMethods.GetCursorPosition();
		return new JsonObject
		{
			["requestedX"] = x,
			["requestedY"] = y,
			["button"] = button,
			["clicks"] = clicks,
			["backend"] = backend,
			["setCursorResult"] = flag,
			["setCursorFallbackUsed"] = flag2,
			["setCursorFallbackResult"] = flag3,
			["moveDetail"] = jsonObject.DeepClone(),
			["cursorBefore"] = PointJson(cursorPosition),
			["cursorAfterMove"] = PointJson(cursorPosition3),
			["cursorAfterClick"] = PointJson(cursorPosition4),
			["virtualScreen"] = new JsonObject
			{
				["left"] = virtualScreenBounds.Left,
				["top"] = virtualScreenBounds.Top,
				["width"] = virtualScreenBounds.Width,
				["height"] = virtualScreenBounds.Height
			},
			["events"] = jsonArray
		};
	}

	public void Drag(int x1, int y1, int x2, int y2, int steps)
	{
		HumanInputMonitor.SuppressBridgeInputFor(250);
		NativeMethods.SetCursorPos(x1, y1);
		HumanInputMonitor.NoteBridgeMousePosition(x1, y1);
		Thread.Sleep(50);
		SendMouse(2u);
		for (int i = 1; i <= steps; i++)
		{
			double num = (double)i / (double)steps;
			int x3 = (int)Math.Round((double)x1 + (double)(x2 - x1) * num);
			int y3 = (int)Math.Round((double)y1 + (double)(y2 - y1) * num);
			HumanInputMonitor.SuppressBridgeInputFor(80);
			NativeMethods.SetCursorPos(x3, y3);
			HumanInputMonitor.NoteBridgeMousePosition(x3, y3);
			Thread.Sleep(12);
		}
		SendMouse(4u);
		Thread.Sleep(50);
	}

	public void TouchDrag(int x1, int y1, int x2, int y2, int steps)
	{
		NativeMethods.InitializeTouchInjection(1, 1);
		NativeMethods.POINTER_TOUCH_INFO[] contacts = new NativeMethods.POINTER_TOUCH_INFO[1];
		contacts[0].pointerInfo.pointerType = 2; // PT_TOUCH
		contacts[0].pointerInfo.pointerId = 1;
		contacts[0].pointerInfo.ptPixelLocation.X = x1;
		contacts[0].pointerInfo.ptPixelLocation.Y = y1;
		contacts[0].pointerInfo.pointerFlags = NativeMethods.POINTER_FLAGS.DOWN | NativeMethods.POINTER_FLAGS.INRANGE | NativeMethods.POINTER_FLAGS.INCONTACT;
		contacts[0].touchFlags = 0;
		contacts[0].touchMask = 0;

		NativeMethods.InjectTouchInput(1, contacts);
		Thread.Sleep(50);

		for (int i = 1; i <= steps; i++)
		{
			double num = (double)i / (double)steps;
			int x3 = (int)Math.Round((double)x1 + (double)(x2 - x1) * num);
			int y3 = (int)Math.Round((double)y1 + (double)(y2 - y1) * num);
			contacts[0].pointerInfo.ptPixelLocation.X = x3;
			contacts[0].pointerInfo.ptPixelLocation.Y = y3;
			contacts[0].pointerInfo.pointerFlags = NativeMethods.POINTER_FLAGS.UPDATE | NativeMethods.POINTER_FLAGS.INRANGE | NativeMethods.POINTER_FLAGS.INCONTACT;
			NativeMethods.InjectTouchInput(1, contacts);
			Thread.Sleep(12);
		}

		contacts[0].pointerInfo.pointerFlags = NativeMethods.POINTER_FLAGS.UP;
		NativeMethods.InjectTouchInput(1, contacts);
		Thread.Sleep(50);
	}

	public void TypeText(string text, nint? targetHwnd = null)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		int num = 0;
		int num2 = 0;
		foreach (char ch in text)
		{
			if (targetHwnd.HasValue && targetHwnd.Value != IntPtr.Zero)
			{
				NativeMethods.SendMessage(targetHwnd.Value, 0x0102, new IntPtr(ch), IntPtr.Zero);
				num++;
				num2++;
				Thread.Sleep(2);
			}
			else
			{
				SendUnicodeKey(ch, keyUp: false);
				SendUnicodeKey(ch, keyUp: true);
				num += 2;
				num2++;
				Thread.Sleep(8);
			}
		}
		stopwatch.Stop();
		AuditLog.Write("input.generator_latency", new
		{
			action = "type_text",
			textLength = text.Length,
			typedChars = num2,
			sendInputEvents = num,
			bridgeLatencyMs = stopwatch.Elapsed.TotalMilliseconds,
			interrupted = (num2 < text.Length)
		});
	}

	public void Hotkey(string keys, nint? targetHwnd = null)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		ushort[] array = keys.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(ToVirtualKey).ToArray();
		if (array.Length == 0)
		{
			throw new McpException(-32602, "Hotkey must contain at least one key.");
		}
		
		if (targetHwnd.HasValue && targetHwnd.Value != IntPtr.Zero)
		{
			for (int i = 0; i < array.Length; i++)
			{
				NativeMethods.SendMessage(targetHwnd.Value, 0x0100, new IntPtr(array[i]), IntPtr.Zero);
				Thread.Sleep(15);
			}
			foreach (ushort item in array.Reverse())
			{
				NativeMethods.SendMessage(targetHwnd.Value, 0x0101, new IntPtr(item), IntPtr.Zero);
				Thread.Sleep(15);
			}
		}
		else
		{
			for (int i = 0; i < array.Length; i++)
			{
				SendKey(array[i], keyUp: false);
				Thread.Sleep(15);
			}
			foreach (ushort item in array.Reverse())
			{
				SendKey(item, keyUp: true);
				Thread.Sleep(15);
			}
		}
		
		stopwatch.Stop();
		AuditLog.Write("input.generator_latency", new
		{
			action = "hotkey",
			keyCount = array.Length,
			sendInputEvents = array.Length * 2,
			bridgeLatencyMs = stopwatch.Elapsed.TotalMilliseconds
		});
	}

	public void Scroll(int amount, nint? targetHwnd = null)
	{
		if (targetHwnd.HasValue && targetHwnd.Value != IntPtr.Zero)
		{
			TargetedScroll(amount, targetHwnd.Value);
			return;
		}
		Stopwatch stopwatch = Stopwatch.StartNew();
		NativeMethods.Input input = NativeMethods.Input.Mouse(0, 0, amount * 120, 2048u);
		uint sendInputEvents = NativeMethods.SendInput(1u, new NativeMethods.Input[1] { input }, Marshal.SizeOf<NativeMethods.Input>());
		stopwatch.Stop();
		AuditLog.Write("input.generator_latency", new
		{
			action = "scroll",
			wheelDelta = amount,
			sendInputEvents = sendInputEvents,
			bridgeLatencyMs = stopwatch.Elapsed.TotalMilliseconds
		});
	}

	public void TargetedScroll(int amount, nint hwnd)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		nint wParam = MakeLParam(0, amount * 120);
		NativeMethods.SendMessage(hwnd, 0x020A, wParam, IntPtr.Zero);
		stopwatch.Stop();
		AuditLog.Write("input.generator_latency", new
		{
			action = "targeted_scroll",
			wheelDelta = amount,
			targetHwnd = hwnd.ToInt64(),
			bridgeLatencyMs = stopwatch.Elapsed.TotalMilliseconds
		});
	}

	public JsonObject MeasureNoopLatency()
	{
		NativeMethods.PointStruct cursorPosition = NativeMethods.GetCursorPosition();
		Stopwatch stopwatch = Stopwatch.StartNew();
		uint num = SendMouseAbsolute(cursorPosition.X, cursorPosition.Y, 1u);
		stopwatch.Stop();
		return new JsonObject
		{
			["action"] = "noop_mouse_move",
			["sendInputEvents"] = num,
			["bridgeLatencyMs"] = stopwatch.Elapsed.TotalMilliseconds,
			["cursor"] = PointJson(cursorPosition),
			["completed"] = num != 0
		};
	}

	private static JsonObject MoveCursorBezier(int startX, int startY, int endX, int endY)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		double num = Math.Sqrt(Math.Pow(endX - startX, 2.0) + Math.Pow(endY - startY, 2.0));
		int num2 = Math.Clamp((int)Math.Ceiling(num / 42.0), 4, 28);
		double num3 = Math.Clamp(num * 0.035, 0.0, 18.0);
		PointF control = new PointF((float)((double)startX + (double)(endX - startX) * 0.34 + Math.Sin(num) * num3), (float)((double)startY + (double)(endY - startY) * 0.18 - Math.Cos(num) * num3));
		PointF control2 = new PointF((float)((double)startX + (double)(endX - startX) * 0.76 - Math.Cos(num / 2.0) * num3), (float)((double)startY + (double)(endY - startY) * 0.88 + Math.Sin(num / 2.0) * num3));
		uint num4 = 0u;
		HumanInputMonitor.SuppressBridgeInputFor(Math.Clamp(num2 * 45, 250, 1800));
		for (int i = 1; i <= num2; i++)
		{
			double t = EaseInOutCubic((double)i / (double)num2);
			PointF pointF = CubicBezier(startX, startY, control, control2, endX, endY, t);
			Point point = ((i == num2) ? Point.Empty : DeterministicJitter(i, num));
			int x = (int)Math.Round(pointF.X + (float)point.X);
			int y = (int)Math.Round(pointF.Y + (float)point.Y);
			num4 += SendMouseAbsolute(x, y, 1u);
			Thread.Sleep(8 + i % 3 * 5);
		}
		if (endX != startX || endY != startY)
		{
			num4 += SendMouseAbsolute(endX, endY, 1u);
		}
		Thread.Sleep(35);
		NativeMethods.PointStruct cursorPosition = NativeMethods.GetCursorPosition();
		stopwatch.Stop();
		bool flag = Math.Abs(cursorPosition.X - endX) <= 2 && Math.Abs(cursorPosition.Y - endY) <= 2;
		JsonObject jsonObject = new JsonObject
		{
			["algorithm"] = "cubic_bezier_auditable_sendinput",
			["steps"] = num2,
			["distancePx"] = num,
			["sendInputEvents"] = num4,
			["bridgeLatencyMs"] = stopwatch.Elapsed.TotalMilliseconds,
			["start"] = new JsonObject
			{
				["x"] = startX,
				["y"] = startY
			},
			["target"] = new JsonObject
			{
				["x"] = endX,
				["y"] = endY
			},
			["final"] = PointJson(cursorPosition),
			["completed"] = flag
		};
		AuditLog.Write("input.generator_latency", jsonObject);
		return jsonObject;
	}

	private static PointF CubicBezier(int startX, int startY, PointF control1, PointF control2, int endX, int endY, double t)
	{
		double num = 1.0 - t;
		double num2 = num * num * num * (double)startX + 3.0 * num * num * t * (double)control1.X + 3.0 * num * t * t * (double)control2.X + t * t * t * (double)endX;
		double num3 = num * num * num * (double)startY + 3.0 * num * num * t * (double)control1.Y + 3.0 * num * t * t * (double)control2.Y + t * t * t * (double)endY;
		return new PointF((float)num2, (float)num3);
	}

	private static double EaseInOutCubic(double t)
	{
		if (!(t < 0.5))
		{
			return 1.0 - Math.Pow(-2.0 * t + 2.0, 3.0) / 2.0;
		}
		return 4.0 * t * t * t;
	}

	private static Point DeterministicJitter(int step, double distance)
	{
		double num = Math.Clamp(distance / 250.0, 0.0, 2.0);
		int x = (int)Math.Round(Math.Sin((double)step * 1.71) * num);
		int y = (int)Math.Round(Math.Cos((double)step * 1.37) * num);
		return new Point(x, y);
	}

	private static ushort ToVirtualKey(string key)
	{
		if (VirtualKeys.TryGetValue(key, out var value))
		{
			return value;
		}
		if (key.Length == 1)
		{
			char c = char.ToUpperInvariant(key[0]);
			if (c >= 'A' && c <= 'Z')
			{
				return c;
			}
			if (c >= '0' && c <= '9')
			{
				return c;
			}
		}
		throw new McpException(-32602, "Unsupported hotkey token: " + key);
	}

	private static uint SendMouse(uint flags)
	{
		HumanInputMonitor.SuppressBridgeInputFor(80);
		NativeMethods.Input input = NativeMethods.Input.Mouse(0, 0, 0, flags);
		return NativeMethods.SendInput(1u, new NativeMethods.Input[1] { input }, Marshal.SizeOf<NativeMethods.Input>());
	}

	private static uint SendMouseEvent(uint flags)
	{
		HumanInputMonitor.SuppressBridgeInputFor(120);
		NativeMethods.MouseEvent(flags, 0u, 0u, 0u, NativeMethods.BridgeInputExtraInfo);
		return 1u;
	}

	private static (nint hwnd, NativeMethods.PointStruct client, nint downResult, nint upResult, bool downSent, bool upSent) SendWindowMessageClick(int x, int y, string button, nint? targetHwnd = null)
	{
		nint num = targetHwnd ?? NativeMethods.WindowFromPoint(new NativeMethods.PointStruct
		{
			X = x,
			Y = y
		});
		if (num == IntPtr.Zero)
		{
			num = NativeMethods.GetForegroundWindow();
		}
		if (num == IntPtr.Zero)
		{
			return (hwnd: IntPtr.Zero, client: new NativeMethods.PointStruct
			{
				X = x,
				Y = y
			}, downResult: IntPtr.Zero, upResult: IntPtr.Zero, downSent: false, upSent: false);
		}
		NativeMethods.PointStruct lpPoint = new NativeMethods.PointStruct
		{
			X = x,
			Y = y
		};
		NativeMethods.ScreenToClient(num, ref lpPoint);
		nint lParam = MakeLParam(lpPoint.X, lpPoint.Y);
		var (msg, msg2, value) = ((button == "right") ? (516, 517, 2) : ((!(button == "middle")) ? (513, 514, 1) : (519, 520, 16)));
		HumanInputMonitor.SuppressBridgeInputFor(250);
		NativeMethods.SendMessage(num, 512, IntPtr.Zero, lParam);
		Thread.Sleep(35);
		nint item = NativeMethods.SendMessage(num, msg, new IntPtr(value), lParam);
		Thread.Sleep(85);
		nint item2 = NativeMethods.SendMessage(num, msg2, IntPtr.Zero, lParam);
		return (hwnd: num, client: lpPoint, downResult: item, upResult: item2, downSent: true, upSent: true);
	}

	private static uint SendMouseAbsolute(int x, int y, uint flags)
	{
		Rectangle virtualScreenBounds = GetVirtualScreenBounds();
		int dx = NormalizeAbsoluteCoordinate(x, virtualScreenBounds.Left, virtualScreenBounds.Width);
		int dy = NormalizeAbsoluteCoordinate(y, virtualScreenBounds.Top, virtualScreenBounds.Height);
		uint flags2 = flags | 0x8000 | 0x4000;
		HumanInputMonitor.SuppressBridgeInputFor(120);
		NativeMethods.Input input = NativeMethods.Input.Mouse(dx, dy, 0, flags2);
		uint num = NativeMethods.SendInput(1u, new NativeMethods.Input[1] { input }, Marshal.SizeOf<NativeMethods.Input>());
		if (num != 0 && (flags & 1) != 0)
		{
			HumanInputMonitor.NoteBridgeMousePosition(x, y);
		}
		return num;
	}

	private static int NormalizeAbsoluteCoordinate(int value, int origin, int size)
	{
		if (size <= 1)
		{
			return 0;
		}
		return Math.Clamp((int)Math.Round((double)(value - origin) * 65535.0 / (double)(size - 1)), 0, 65535);
	}

	private static nint MakeLParam(int low, int high)
	{
		return new IntPtr(((short)low & 0xFFFF) | (((short)high & 0xFFFF) << 16));
	}

	private static Rectangle GetVirtualScreenBounds()
	{
		int systemMetrics = NativeMethods.GetSystemMetrics(76);
		int systemMetrics2 = NativeMethods.GetSystemMetrics(77);
		int systemMetrics3 = NativeMethods.GetSystemMetrics(78);
		int systemMetrics4 = NativeMethods.GetSystemMetrics(79);
		if (systemMetrics3 <= 0 || systemMetrics4 <= 0)
		{
			return SystemInformation.VirtualScreen;
		}
		return new Rectangle(systemMetrics, systemMetrics2, systemMetrics3, systemMetrics4);
	}

	private static JsonObject PointJson(NativeMethods.PointStruct point)
	{
		return new JsonObject
		{
			["x"] = point.X,
			["y"] = point.Y
		};
	}

	private static void SendUnicodeKey(char ch, bool keyUp)
	{
		HumanInputMonitor.SuppressBridgeInputFor(40);
		uint flags = (uint)(4 | (keyUp ? 2 : 0));
		NativeMethods.Input input = NativeMethods.Input.Keyboard(0, ch, flags);
		NativeMethods.SendInput(1u, new NativeMethods.Input[1] { input }, Marshal.SizeOf<NativeMethods.Input>());
	}

	private static void SendKey(ushort virtualKey, bool keyUp)
	{
		HumanInputMonitor.SuppressBridgeInputFor(40);
		uint num = NativeMethods.MapVirtualKey(virtualKey, 0u);
		uint flags = 8u | (IsExtendedVirtualKey(virtualKey) ? 1u : 0u) | (uint)(keyUp ? 2 : 0);
		NativeMethods.Input input = NativeMethods.Input.Keyboard(0, (char)num, flags);
		NativeMethods.SendInput(1u, new NativeMethods.Input[1] { input }, Marshal.SizeOf<NativeMethods.Input>());
	}

	private static bool IsExtendedVirtualKey(ushort virtualKey)
	{
		switch (virtualKey)
		{
		case 33:
		case 34:
		case 35:
		case 36:
		case 37:
		case 38:
		case 39:
		case 40:
		case 45:
		case 46:
		case 91:
		case 92:
		case 111:
		case 161:
		case 162:
		case 163:
		case 164:
		case 165:
			return true;
		default:
			return false;
		}
	}
}
