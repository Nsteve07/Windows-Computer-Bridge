using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace WindowsComputerBridge;

internal static class SelfTest
{
	public static Task<SelfTestResult> RunAsync()
	{
		List<JsonObject> list = new List<JsonObject>();
		bool flag = true;
		try
		{
			ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
			list.Add(new JsonObject
			{
				["name"] = "active_window",
				["success"] = (object)activeWindow != null,
				["title"] = activeWindow?.Title ?? "",
				["processName"] = activeWindow?.ProcessName ?? ""
			});
		}
		catch (Exception ex)
		{
			flag = false;
			list.Add(Fail("active_window", ex));
		}
		try
		{
			ScreenCaptureResult screenCaptureResult = ScreenCapture.Capture(null);
			list.Add(new JsonObject
			{
				["name"] = "screenshot_capture",
				["success"] = File.Exists(screenCaptureResult.Path),
				["path"] = screenCaptureResult.Path,
				["sha256"] = screenCaptureResult.Sha256,
				["bytes"] = screenCaptureResult.Bytes
			});
		}
		catch (Exception ex2)
		{
			flag = false;
			list.Add(Fail("screenshot_capture", ex2));
		}
		try
		{
			List<JsonNode> list2 = AccessibilityReader.ReadActiveWindow(2, 40);
			list.Add(new JsonObject
			{
				["name"] = "uia_tree",
				["success"] = list2.Count > 0,
				["returnedElements"] = list2.Count
			});
		}
		catch (Exception ex3)
		{
			flag = false;
			list.Add(Fail("uia_tree", ex3));
		}
		try
		{
			AuditLog.Write("self_test", new
			{
				checks = list.Count
			});
			list.Add(new JsonObject
			{
				["name"] = "audit_log",
				["success"] = true,
				["logDir"] = RuntimePaths.LogDir
			});
		}
		catch (Exception ex4)
		{
			flag = false;
			list.Add(Fail("audit_log", ex4));
		}
		try
		{
			JsonObject jsonObject = InputController.MeasureNoopLatency();
			list.Add(new JsonObject
			{
				["name"] = "input_generator_latency",
				["success"] = jsonObject["completed"]?.GetValue<bool>() ?? false,
				["latency"] = jsonObject.DeepClone()
			});
		}
		catch (Exception ex5)
		{
			flag = false;
			list.Add(Fail("input_generator_latency", ex5));
		}
		flag = flag && list.All((JsonObject x) => x["success"]?.GetValue<bool>() ?? false);
		return Task.FromResult(new SelfTestResult(flag, RuntimePaths.PolicyPath, RuntimePaths.LogDir, list));
	}

	private static JsonObject Fail(string name, Exception ex)
	{
		return new JsonObject
		{
			["name"] = name,
			["success"] = false,
			["error"] = ex.Message
		};
	}
}
