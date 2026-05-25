using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;

namespace WindowsComputerBridge;

internal static class VisualInspector
{
	public static JsonObject CaptureBaseline(string name, ActiveWindowInfo? targetWindow, bool activeWindowOnly)
	{
		ScreenCaptureResult screenCaptureResult = ScreenCapture.Capture(targetWindow);
		string text = BaselinePath(name);
		File.Copy(screenCaptureResult.Path, text, overwrite: true);
		byte[] array = File.ReadAllBytes(text);
		return new JsonObject
		{
			["status"] = "baseline_captured",
			["name"] = name,
			["path"] = text,
			["sha256"] = Convert.ToHexString(SHA256.HashData(array)),
			["bytes"] = array.Length,
			["sourceScreenshotPath"] = screenCaptureResult.Path,
			["targetWindow"] = DesktopState.ActiveWindowJson(targetWindow),
			["activeWindowOnly"] = activeWindowOnly
		};
	}

	public static JsonObject CompareToBaseline(string name, ActiveWindowInfo? targetWindow, int threshold)
	{
		string text = BaselinePath(name);
		if (!File.Exists(text))
		{
			throw new McpException(-32300, "Visual baseline not found: " + text);
		}
		ScreenCaptureResult screenCaptureResult = ScreenCapture.Capture(targetWindow);
		using Bitmap a = new Bitmap(text);
		using Bitmap b = new Bitmap(screenCaptureResult.Path);
		JsonObject jsonObject = CompareBitmaps(a, b, threshold);
		jsonObject["baselinePath"] = text;
		jsonObject["currentPath"] = screenCaptureResult.Path;
		jsonObject["currentSha256"] = screenCaptureResult.Sha256;
		jsonObject["targetWindow"] = DesktopState.ActiveWindowJson(targetWindow);
		jsonObject["threshold"] = threshold;
		return jsonObject;
	}

	public static JsonObject DetectFlicker(int durationMs, int samples, ActiveWindowInfo? targetWindow, int threshold)
	{
		List<ScreenCaptureResult> list = new List<ScreenCaptureResult>();
		int millisecondsTimeout = Math.Max(1, durationMs / Math.Max(1, samples - 1));
		for (int i = 0; i < samples; i++)
		{
			list.Add(ScreenCapture.Capture(targetWindow));
			if (i < samples - 1)
			{
				Thread.Sleep(millisecondsTimeout);
			}
		}
		JsonArray jsonArray = new JsonArray();
		double num = 0.0;
		for (int j = 1; j < list.Count; j++)
		{
			using Bitmap a = new Bitmap(list[j - 1].Path);
			using Bitmap b = new Bitmap(list[j].Path);
			JsonObject jsonObject = CompareBitmaps(a, b, threshold);
			double num2 = jsonObject["changedRatio"]?.GetValue<double>() ?? 0.0;
			num = Math.Max(num, num2);
			jsonArray.Add(new JsonObject
			{
				["from"] = list[j - 1].Path,
				["to"] = list[j].Path,
				["changedRatio"] = num2,
				["changedRegions"] = jsonObject["changedRegions"]?.DeepClone()
			});
		}
		JsonObject obj = new JsonObject
		{
			["status"] = "flicker_sampled",
			["durationMs"] = durationMs,
			["samples"] = samples,
			["threshold"] = threshold,
			["maxChangedRatio"] = num,
			["flickerLikely"] = num > 0.02,
			["confidence"] = ((num > 0.02) ? "medium" : "low"),
			["targetWindow"] = DesktopState.ActiveWindowJson(targetWindow),
			["note"] = "Heuristic frame-to-frame pixel comparison; animations can produce false positives."
		};
		JsonNode[] array = list.Select((ScreenCaptureResult c) => JsonValue.Create(c.Path)).ToArray();
		obj["frames"] = new JsonArray((ReadOnlySpan<JsonNode?>)array);
		obj["diffs"] = jsonArray;
		return obj;
	}

	public static JsonObject DetectLayoutShift(int durationMs, int maxDepth, int maxElements, int minShiftPx, ActiveWindowInfo? targetWindow)
	{
		ActiveWindowInfo activeWindowInfo = targetWindow ?? DesktopState.GetActiveWindow();
		Dictionary<string, NativeMethods.Rect> dictionary = FlattenElements(AccessibilityReader.ReadWindow(activeWindowInfo, maxDepth, maxElements));
		Thread.Sleep(durationMs);
		Dictionary<string, NativeMethods.Rect> dictionary2 = FlattenElements(AccessibilityReader.ReadWindow(activeWindowInfo, maxDepth, maxElements));
		JsonArray jsonArray = new JsonArray();
		foreach (var (text2, rect2) in dictionary)
		{
			if (dictionary2.TryGetValue(text2, out var value))
			{
				int num = Math.Abs(rect2.Left - value.Left);
				int num2 = Math.Abs(rect2.Top - value.Top);
				if (num >= minShiftPx || num2 >= minShiftPx)
				{
					jsonArray.Add(new JsonObject
					{
						["key"] = text2,
						["dx"] = num,
						["dy"] = num2,
						["before"] = RectJson(rect2),
						["after"] = RectJson(value)
					});
				}
			}
		}
		return new JsonObject
		{
			["status"] = "layout_shift_sampled",
			["durationMs"] = durationMs,
			["minShiftPx"] = minShiftPx,
			["shiftCount"] = jsonArray.Count,
			["layoutShiftLikely"] = jsonArray.Count > 0,
			["confidence"] = ((jsonArray.Count > 0) ? "medium" : "low"),
			["targetWindow"] = DesktopState.ActiveWindowJson(activeWindowInfo),
			["note"] = "Heuristic UI Automation bounds comparison; invisible or custom-rendered controls may not be represented.",
			["shifts"] = jsonArray
		};
	}

	public static JsonObject DetectBugs(int maxDepth, int maxElements, ActiveWindowInfo? targetWindow)
	{
		ActiveWindowInfo activeWindowInfo = targetWindow ?? DesktopState.GetActiveWindow();
		JsonArray jsonArray = new JsonArray();
		if ((object)activeWindowInfo == null)
		{
			return new JsonObject
			{
				["issueCount"] = 1,
				["issues"] = new JsonArray((JsonNode)new JsonObject
				{
					["type"] = "no_active_window",
					["confidence"] = "high"
				})
			};
		}
		NativeMethods.Rect rect = activeWindowInfo.Rect;
		foreach (JsonNode item in AccessibilityReader.ReadWindow(activeWindowInfo, maxDepth, maxElements))
		{
			if (!(item is JsonObject jsonObject))
			{
				continue;
			}
			string text = jsonObject["name"]?.GetValue<string>() ?? "";
			string text2 = jsonObject["controlType"]?.GetValue<string>() ?? "";
			NativeMethods.Rect rect2 = ExtractRect(jsonObject["bounds"] as JsonObject);
			if (rect2.Width <= 0 || rect2.Height <= 0)
			{
				jsonArray.Add(Issue("zero_or_negative_bounds", "medium", text, text2, rect2, "Element reports invalid bounds."));
				continue;
			}
			if (rect2.Left < rect.Left - 4 || rect2.Top < rect.Top - 4 || rect2.Right > rect.Right + 4 || rect2.Bottom > rect.Bottom + 4)
			{
				jsonArray.Add(Issue("possible_overflow_outside_window", "medium", text, text2, rect2, "UIA bounds extend outside active window."));
			}
			if (!string.IsNullOrWhiteSpace(text) && text2.Contains("Text", StringComparison.OrdinalIgnoreCase) && (rect2.Width < 18 || rect2.Height < 8))
			{
				jsonArray.Add(Issue("possible_text_cutoff", "low", text, text2, rect2, "Named text element has very small visual bounds."));
			}
		}
		return new JsonObject
		{
			["activeWindow"] = DesktopState.ActiveWindowJson(activeWindowInfo),
			["issueCount"] = jsonArray.Count,
			["issues"] = jsonArray,
			["confidence"] = ((jsonArray.Count > 0) ? "low_to_medium" : "low"),
			["note"] = "Heuristic UIA-based detector. It can flag likely clipping/overflow, but pixel-perfect confirmation requires screenshot review or visual baseline comparison."
		};
	}

	private static JsonObject CompareBitmaps(Bitmap a, Bitmap b, int threshold)
	{
		if (a.Width != b.Width || a.Height != b.Height)
		{
			return new JsonObject
			{
				["status"] = "size_mismatch",
				["changedRatio"] = 1.0,
				["baselineSize"] = new JsonObject
				{
					["width"] = a.Width,
					["height"] = a.Height
				},
				["currentSize"] = new JsonObject
				{
					["width"] = b.Width,
					["height"] = b.Height
				},
				["changedRegions"] = new JsonArray()
			};
		}
		int num = 0;
		int num2 = 0;
		int num3 = a.Width;
		int num4 = a.Height;
		int num5 = 0;
		int num6 = 0;
		int num7 = 12;
		int num8 = 8;
		int[,] array = new int[num7, num8];
		for (int i = 0; i < a.Height; i += 3)
		{
			for (int j = 0; j < a.Width; j += 3)
			{
				num2++;
				Color pixel = a.GetPixel(j, i);
				Color pixel2 = b.GetPixel(j, i);
				if (Math.Abs(pixel.R - pixel2.R) + Math.Abs(pixel.G - pixel2.G) + Math.Abs(pixel.B - pixel2.B) > threshold * 3)
				{
					num++;
					num3 = Math.Min(num3, j);
					num4 = Math.Min(num4, i);
					num5 = Math.Max(num5, j);
					num6 = Math.Max(num6, i);
					int num9 = Math.Min(num7 - 1, j * num7 / a.Width);
					int num10 = Math.Min(num8 - 1, i * num8 / a.Height);
					array[num9, num10]++;
				}
			}
		}
		JsonArray jsonArray = new JsonArray();
		int num11 = Math.Max(3, a.Width / num7 / 3 * (a.Height / num8 / 3) / 20);
		for (int k = 0; k < num8; k++)
		{
			for (int l = 0; l < num7; l++)
			{
				if (array[l, k] >= num11)
				{
					jsonArray.Add(new JsonObject
					{
						["left"] = l * a.Width / num7,
						["top"] = k * a.Height / num8,
						["width"] = a.Width / num7,
						["height"] = a.Height / num8,
						["changedSamples"] = array[l, k]
					});
				}
			}
		}
		double num12 = ((num2 == 0) ? 0.0 : ((double)num / (double)num2));
		return new JsonObject
		{
			["status"] = "compared",
			["changed"] = num > 0,
			["changedRatio"] = num12,
			["sampledPixels"] = num2,
			["changedSamples"] = num,
			["changedBoundingBox"] = ((num == 0) ? null : new JsonObject
			{
				["left"] = num3,
				["top"] = num4,
				["width"] = Math.Max(1, num5 - num3 + 3),
				["height"] = Math.Max(1, num6 - num4 + 3)
			}),
			["changedRegions"] = jsonArray
		};
	}

	private static Dictionary<string, NativeMethods.Rect> FlattenElements(List<JsonNode?> elements)
	{
		Dictionary<string, NativeMethods.Rect> dictionary = new Dictionary<string, NativeMethods.Rect>();
		foreach (JsonNode element in elements)
		{
			if (element is JsonObject jsonObject)
			{
				string value = jsonObject["name"]?.GetValue<string>() ?? "";
				string value2 = jsonObject["controlType"]?.GetValue<string>() ?? "";
				string value3 = jsonObject["automationId"]?.GetValue<string>() ?? "";
				if (!string.IsNullOrWhiteSpace(value) || !string.IsNullOrWhiteSpace(value3))
				{
					string key = $"{value2}|{value3}|{value}";
					dictionary[key] = ExtractRect(jsonObject["bounds"] as JsonObject);
				}
			}
		}
		return dictionary;
	}

	private static NativeMethods.Rect ExtractRect(JsonObject? obj)
	{
		if (obj == null)
		{
			return default(NativeMethods.Rect);
		}
		int num = obj["left"]?.GetValue<int>() ?? 0;
		int num2 = obj["top"]?.GetValue<int>() ?? 0;
		int num3 = obj["width"]?.GetValue<int>() ?? 0;
		int num4 = obj["height"]?.GetValue<int>() ?? 0;
		return new NativeMethods.Rect
		{
			Left = num,
			Top = num2,
			Right = num + num3,
			Bottom = num2 + num4
		};
	}

	private static JsonObject RectJson(NativeMethods.Rect rect)
	{
		return new JsonObject
		{
			["left"] = rect.Left,
			["top"] = rect.Top,
			["width"] = rect.Width,
			["height"] = rect.Height
		};
	}

	private static JsonObject Issue(string type, string confidence, string name, string controlType, NativeMethods.Rect rect, string note)
	{
		return new JsonObject
		{
			["type"] = type,
			["confidence"] = confidence,
			["name"] = ((name.Length <= 120) ? name : name.Substring(0, 120)),
			["controlType"] = controlType,
			["bounds"] = RectJson(rect),
			["note"] = note
		};
	}

	private static string BaselinePath(string name)
	{
		string text = Regex.Replace(name.Trim(), "[^a-zA-Z0-9_.-]+", "_");
		if (string.IsNullOrWhiteSpace(text))
		{
			throw new McpException(-32301, "Baseline name is empty after sanitization.");
		}
		return Path.Combine(RuntimePaths.BaselineDir, text + ".png");
	}
}
