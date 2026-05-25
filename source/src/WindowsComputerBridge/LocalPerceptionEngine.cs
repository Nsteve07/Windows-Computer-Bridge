using System;
using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WindowsComputerBridge;

public static class LocalPerceptionEngine
{
	private static JsonObject? _lastUiaCache;

	private static JsonObject? _lastOcrCache;

	private static string? _lastOcrError;

	private static DateTime _lastOcrRefreshUtc = DateTime.MinValue;

	private static long _frameId = 0L;

	private static readonly SemaphoreSlim PerceptionGate = new SemaphoreSlim(1, 1);

	private static readonly SemaphoreSlim OcrGate = new SemaphoreSlim(1, 1);

	public static Task<JsonObject> PerceiveAsync()
	{
		return PerceiveAsync(LocalPerceptionOptions.Full);
	}

	public static async Task<JsonObject> PerceiveAsync(LocalPerceptionOptions options)
	{
		await PerceptionGate.WaitAsync();
		try
		{
			return await PerceiveCoreAsync(options);
		}
		finally
		{
			PerceptionGate.Release();
		}
	}

	private static async Task<JsonObject> PerceiveCoreAsync(LocalPerceptionOptions options)
	{
		Stopwatch totalSw = Stopwatch.StartNew();
		Stopwatch captureSw = Stopwatch.StartNew();
		var (hasChanged, dirtyRegions) = VisualStateCache.CheckDirtyState();
		captureSw.Stop();
		if (hasChanged)
		{
			_frameId++;
		}
		ActiveWindowInfo activeWindow = DesktopState.GetActiveWindow();
		Stopwatch uiaSw = Stopwatch.StartNew();
		if (hasChanged || _lastUiaCache == null)
		{
			try
			{
				_lastUiaCache = await BridgeTools.AccessibilityTreeAsync(JsonDocument.Parse("{}").RootElement);
			}
			catch (Exception ex)
			{
				_lastUiaCache = new JsonObject { ["error"] = ex.Message };
			}
		}
		uiaSw.Stop();
		Stopwatch ocrSw = Stopwatch.StartNew();
		string text = "cache";
		if (options.IncludeOcr && (hasChanged || _lastOcrCache == null))
		{
			await RefreshOcrCacheAsync(waitForSlot: true);
			text = "full";
		}
		else if (options.AllowBackgroundOcr && ShouldRefreshBackgroundOcr(hasChanged, options.BackgroundOcrMinIntervalMs))
		{
			Task.Run(() => RefreshOcrCacheAsync(waitForSlot: false));
			text = ((_lastOcrCache == null) ? "background_refresh_no_cache" : "background_refresh_cached");
		}
		else if (_lastOcrCache == null)
		{
			text = "skipped_no_cache";
		}
		ocrSw.Stop();
		JsonArray value = ExtractInteractiveElements(_lastUiaCache);
		JsonArray value2 = ExtractVisibleText(_lastOcrCache);
		Rectangle virtualScreen = SystemInformation.VirtualScreen;
		JsonArray jsonArray = new JsonArray();
		if (dirtyRegions > 0)
		{
			jsonArray.Add(new JsonArray { virtualScreen.Left, virtualScreen.Top, virtualScreen.Width, virtualScreen.Height });
		}
		Point position = Cursor.Position;
		totalSw.Stop();
		return new JsonObject
		{
			["frame_id"] = _frameId,
			["timestamp_utc"] = DateTime.UtcNow.ToString("o"),
			["active_window"] = ((activeWindow != null) ? new JsonObject
			{
				["title"] = activeWindow.Title,
				["process"] = activeWindow.ProcessName,
				["hwnd"] = $"0x{activeWindow.Handle:X}",
				["bounds"] = new JsonArray
				{
					activeWindow.Rect.Left,
					activeWindow.Rect.Top,
					activeWindow.Rect.Right - activeWindow.Rect.Left,
					activeWindow.Rect.Bottom - activeWindow.Rect.Top
				},
				["dpi_scale"] = 1.0
			} : null),
			["screen"] = new JsonObject
			{
				["left"] = virtualScreen.Left,
				["top"] = virtualScreen.Top,
				["width"] = virtualScreen.Width,
				["height"] = virtualScreen.Height,
				["changed"] = hasChanged,
				["dirty_regions"] = jsonArray,
				["screenshot_sha256"] = null
			},
			["cursor_position"] = new JsonObject
			{
				["x"] = position.X,
				["y"] = position.Y
			},
			["interactive_elements"] = value,
			["visible_text"] = value2,
			["state"] = new JsonObject
			{
				["loading"] = false,
				["modal"] = false,
				["error_dialog"] = false,
				["stale"] = !hasChanged
			},
			["last_action_result"] = AutonomyController.LastActionResultJson(),
			["latency_ms"] = new JsonObject
			{
				["capture_check"] = captureSw.ElapsedMilliseconds,
				["cache_hit"] = !hasChanged,
				["uia"] = uiaSw.ElapsedMilliseconds,
				["ocr"] = ocrSw.ElapsedMilliseconds,
				["ocr_mode"] = text,
				["ocr_cache_available"] = _lastOcrCache != null,
				["ocr_background_inflight"] = OcrGate.CurrentCount == 0,
				["ocr_last_success_utc"] = ((_lastOcrRefreshUtc == DateTime.MinValue) ? null : _lastOcrRefreshUtc.ToString("o")),
				["ocr_last_error"] = _lastOcrError,
				["total"] = totalSw.ElapsedMilliseconds
			}
		};
	}

	private static bool ShouldRefreshBackgroundOcr(bool hasChanged, int minIntervalMs)
	{
		if (!hasChanged && _lastOcrCache != null)
		{
			return false;
		}
		if (OcrGate.CurrentCount == 0)
		{
			return false;
		}
		if (_lastOcrCache == null)
		{
			return true;
		}
		return (DateTime.UtcNow - _lastOcrRefreshUtc).TotalMilliseconds >= (double)minIntervalMs;
	}

	private static async Task RefreshOcrCacheAsync(bool waitForSlot)
	{
		if (waitForSlot)
		{
			await OcrGate.WaitAsync();
		}
		else if (!(await OcrGate.WaitAsync(0)))
		{
			return;
		}
		try
		{
			_lastOcrCache = await BridgeTools.OcrScreenAsync(JsonDocument.Parse("{}").RootElement);
			_lastOcrRefreshUtc = DateTime.UtcNow;
			_lastOcrError = null;
		}
		catch (Exception ex)
		{
			if (_lastOcrCache == null)
			{
				_lastOcrCache = new JsonObject { ["error"] = ex.Message };
			}
			_lastOcrError = ex.Message;
		}
		finally
		{
			OcrGate.Release();
		}
	}

	private static JsonArray ExtractInteractiveElements(JsonObject? uiaTreeResult)
	{
		JsonArray jsonArray = new JsonArray();
		if (uiaTreeResult == null || !uiaTreeResult.ContainsKey("elements"))
		{
			return jsonArray;
		}
		JsonArray jsonArray2 = uiaTreeResult["elements"]?.AsArray();
		if (jsonArray2 != null)
		{
			foreach (JsonNode item in jsonArray2)
			{
				if (item is JsonObject node)
				{
					TraverseAndExtract(node, jsonArray);
				}
			}
		}
		return jsonArray;
	}

	private static JsonArray ExtractVisibleText(JsonObject? ocrResult)
	{
		JsonArray jsonArray = new JsonArray();
		if (ocrResult == null)
		{
			return jsonArray;
		}
		JsonObject jsonObject = ocrResult["captureBounds"]?.AsObject();
		double offsetX = ((jsonObject != null) ? GetDouble(jsonObject, "left", "x") : 0.0);
		double offsetY = ((jsonObject != null) ? GetDouble(jsonObject, "top", "y") : 0.0);
		string text = ocrResult["text"]?.GetValue<string>();
		if (!string.IsNullOrWhiteSpace(text))
		{
			jsonArray.Add(new JsonObject
			{
				["text"] = text.Trim(),
				["bbox"] = BoundsObjectToArray(jsonObject),
				["confidence"] = 0.9,
				["source"] = "ocr"
			});
		}
		if (ocrResult["words"] is JsonArray jsonArray2)
		{
			foreach (JsonNode item in jsonArray2)
			{
				if (item is JsonObject jsonObject2)
				{
					string text2 = jsonObject2["text"]?.GetValue<string>();
					JsonObject jsonObject3 = jsonObject2["bounds"]?.AsObject();
					if (!string.IsNullOrWhiteSpace(text2) && jsonObject3 != null)
					{
						jsonArray.Add(new JsonObject
						{
							["text"] = text2,
							["bbox"] = BoundsObjectToArray(jsonObject3, offsetX, offsetY),
							["confidence"] = GetDouble(jsonObject2, "confidence", "confidence"),
							["source"] = "ocr"
						});
					}
				}
			}
		}
		return jsonArray;
	}

	private static void TraverseAndExtract(JsonObject node, JsonArray list)
	{
		string text = (node["controlType"]?.GetValue<string>())?.Replace("ControlType.", "").ToLowerInvariant();
		string text2 = node["name"]?.GetValue<string>();
		string text3 = node["automationId"]?.GetValue<string>();
		JsonObject jsonObject = node["bounds"]?.AsObject();
		bool flag = node["isKeyboardFocusable"]?.GetValue<bool>() ?? false;
		bool flag2 = node["isEnabled"]?.GetValue<bool>() ?? true;
		bool flag3 = node["isOffscreen"]?.GetValue<bool>() ?? false;
		int num;
		switch (text)
		{
		default:
			num = ((text == "hyperlink") ? 1 : 0);
			break;
		case "button":
		case "edit":
		case "menuitem":
		case "listitem":
		case "document":
		case "pane":
		case "window":
		case "menubar":
		case "text":
		case "checkbox":
		case "combobox":
			num = 1;
			break;
		}
		if (((uint)num | (flag ? 1u : 0u)) != 0 && jsonObject != null)
		{
			list.Add(new JsonObject
			{
				["id"] = "uia:" + text + ":" + (text3 ?? text2 ?? "unknown"),
				["type"] = text ?? "unknown",
				["text"] = (string.IsNullOrEmpty(text2) ? "" : text2),
				["automation_id"] = text3 ?? "",
				["bbox"] = new JsonArray
				{
					GetDouble(jsonObject, "left", "x"),
					GetDouble(jsonObject, "top", "y"),
					GetDouble(jsonObject, "width", "width"),
					GetDouble(jsonObject, "height", "height")
				},
				["enabled"] = flag2,
				["visible"] = !flag3,
				["confidence"] = 0.98,
				["source"] = "uia"
			});
		}
	}

	private static double GetDouble(JsonObject obj, string key1, string key2)
	{
		if (TryGetNumber(obj, key1, out var result))
		{
			return result;
		}
		if (TryGetNumber(obj, key2, out var result2))
		{
			return result2;
		}
		return 0.0;
	}

	private static JsonArray BoundsObjectToArray(JsonObject? bounds, double offsetX = 0.0, double offsetY = 0.0)
	{
		if (bounds == null)
		{
			return new JsonArray { 0, 0, 0, 0 };
		}
		return new JsonArray
		{
			GetDouble(bounds, "left", "x") + offsetX,
			GetDouble(bounds, "top", "y") + offsetY,
			GetDouble(bounds, "width", "width"),
			GetDouble(bounds, "height", "height")
		};
	}

	private static bool TryGetNumber(JsonObject obj, string key, out double result)
	{
		result = 0.0;
		if (obj.ContainsKey(key) && obj[key] is JsonValue jsonValue)
		{
			if (jsonValue.TryGetValue<double>(out var value))
			{
				result = value;
				return true;
			}
			if (jsonValue.TryGetValue<int>(out var value2))
			{
				result = value2;
				return true;
			}
		}
		return false;
	}
}
