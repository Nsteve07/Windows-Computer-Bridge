using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace WindowsComputerBridge;

internal static class CdpBridge
{
	private static readonly HttpClient Client = new HttpClient
	{
		Timeout = TimeSpan.FromSeconds(8L)
	};

	public static async Task<JsonObject> StartBrowserAsync(string browser, int port, string url, bool enableNativePrompts = false, bool forceAccessibility = true, string[]? extraArgs = null)
	{
		string exe = FindBrowser(browser);
		if (exe == null)
		{
			throw new McpException(-32100, "Browser executable not found for '" + browser + "'.");
		}
		string profile = Path.Combine(RuntimePaths.Root, "cdp-profiles", $"{browser}-{port}");
		Directory.CreateDirectory(profile);
		ProcessStartInfo processStartInfo = new ProcessStartInfo
		{
			FileName = exe,
			UseShellExecute = true
		};
		processStartInfo.ArgumentList.Add($"--remote-debugging-port={port}");
		processStartInfo.ArgumentList.Add("--user-data-dir=" + profile);
		processStartInfo.ArgumentList.Add("--no-first-run");
		processStartInfo.ArgumentList.Add("--no-default-browser-check");
		if (forceAccessibility)
		{
			processStartInfo.ArgumentList.Add("--force-renderer-accessibility");
		}
		if (!enableNativePrompts)
		{
			processStartInfo.ArgumentList.Add("--disable-sync");
			processStartInfo.ArgumentList.Add("--disable-extensions");
			processStartInfo.ArgumentList.Add("--disable-notifications");
			processStartInfo.ArgumentList.Add("--disable-save-password-bubble");
			processStartInfo.ArgumentList.Add("--disable-features=Translate,TranslateUI");
		}
		string[] array = extraArgs ?? Array.Empty<string>();
		foreach (string text in array)
		{
			if (!string.IsNullOrWhiteSpace(text))
			{
				processStartInfo.ArgumentList.Add(text);
			}
		}
		processStartInfo.ArgumentList.Add("--new-window");
		processStartInfo.ArgumentList.Add(url);
		Process process = Process.Start(processStartInfo);
		bool flag = await WaitForCdpAsync(port, TimeSpan.FromSeconds(8L));
		return new JsonObject
		{
			["status"] = (flag ? "browser_started_cdp_ready" : "browser_started_cdp_not_ready"),
			["browser"] = browser,
			["executable"] = exe,
			["processId"] = process?.Id,
			["port"] = port,
			["url"] = url,
			["enableNativePrompts"] = enableNativePrompts,
			["forceAccessibility"] = forceAccessibility,
			["profile"] = profile,
			["endpoint"] = $"http://127.0.0.1:{port}"
		};
	}

	public static async Task<JsonObject> ListTargetsAsync(int port)
	{
		using JsonDocument jsonDocument = JsonDocument.Parse(await Client.GetStringAsync($"http://127.0.0.1:{port}/json/list"));
		JsonArray jsonArray = new JsonArray();
		foreach (JsonElement item in jsonDocument.RootElement.EnumerateArray())
		{
			jsonArray.Add(new JsonObject
			{
				["id"] = (item.TryGetProperty("id", out var value) ? value.GetString() : ""),
				["type"] = (item.TryGetProperty("type", out var value2) ? value2.GetString() : ""),
				["title"] = (item.TryGetProperty("title", out var value3) ? value3.GetString() : ""),
				["url"] = (item.TryGetProperty("url", out var value4) ? value4.GetString() : ""),
				["webSocketDebuggerUrl"] = (item.TryGetProperty("webSocketDebuggerUrl", out var value5) ? value5.GetString() : "")
			});
		}
		return new JsonObject
		{
			["port"] = port,
			["count"] = jsonArray.Count,
			["targets"] = jsonArray
		};
	}

	public static async Task<JsonObject> NavigateAsync(int port, string targetId, string url)
	{
		JsonNode value = await SendCommandAsync(await GetTargetWebSocketAsync(port, targetId), "Page.navigate", new JsonObject { ["url"] = url });
		return new JsonObject
		{
			["status"] = "navigated",
			["port"] = port,
			["targetId"] = targetId,
			["url"] = url,
			["cdpResponse"] = value
		};
	}

	public static async Task<JsonObject> EvaluateAsync(int port, string targetId, string expression, string targetUrlContains = "", string targetTitleContains = "")
	{
		JsonNode value = await SendCommandAsync(await GetTargetWebSocketAsync(port, targetId, targetUrlContains, targetTitleContains), "Runtime.evaluate", new JsonObject
		{
			["expression"] = expression,
			["returnByValue"] = true,
			["awaitPromise"] = true
		});
		return new JsonObject
		{
			["status"] = "evaluated",
			["port"] = port,
			["targetId"] = targetId,
			["targetUrlContains"] = targetUrlContains,
			["targetTitleContains"] = targetTitleContains,
			["expressionSha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expression))),
			["cdpResponse"] = value
		};
	}

	public static async Task<JsonObject> ScreenshotAsync(int port, string targetId, bool fullPage, string targetUrlContains = "", string targetTitleContains = "")
	{
		string ws = await GetTargetWebSocketAsync(port, targetId, targetUrlContains, targetTitleContains);
		await SendCommandAsync(ws, "Page.enable", new JsonObject());
		if (fullPage)
		{
			await SendCommandAsync(ws, "Runtime.evaluate", new JsonObject
			{
				["expression"] = "new Promise(resolve => { window.scrollTo(0, 0); setTimeout(resolve, 50); })",
				["awaitPromise"] = true
			});
		}
		string obj = (await SendCommandAsync(ws, "Page.captureScreenshot", new JsonObject
		{
			["format"] = "png",
			["captureBeyondViewport"] = fullPage
		}))?["result"]?["data"]?.GetValue<string>() ?? "";
		if (string.IsNullOrWhiteSpace(obj))
		{
			throw new McpException(-32101, "CDP screenshot response did not contain image data.");
		}
		byte[] array = Convert.FromBase64String(obj);
		string text = Path.Combine(RuntimePaths.ScreenshotDir, $"cdp_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}.png");
		File.WriteAllBytes(text, array);
		return new JsonObject
		{
			["status"] = "screenshot_captured",
			["path"] = text,
			["sha256"] = Convert.ToHexString(SHA256.HashData(array)),
			["bytes"] = array.Length,
			["port"] = port,
			["targetId"] = targetId,
			["targetUrlContains"] = targetUrlContains,
			["targetTitleContains"] = targetTitleContains,
			["fullPage"] = fullPage
		};
	}

	public static async Task<JsonObject> ClickSelectorAsync(int port, string targetId, string targetUrlContains, string targetTitleContains, string selector, int waitAfterMs)
	{
		JsonObject before = await ScreenshotAsync(port, targetId, fullPage: false, targetUrlContains, targetTitleContains);
		string text = JsonSerializer.Serialize(selector);
		string expression = "(() => {\n  const selector = " + text + ";\n  const el = document.querySelector(selector);\n  if (!el) return { ok: false, reason: \"selector_not_found\", selector };\n  el.scrollIntoView({ block: \"center\", inline: \"center\" });\n  const rect = el.getBoundingClientRect();\n  const style = getComputedStyle(el);\n  const disabled = !!el.disabled || el.getAttribute(\"aria-disabled\") === \"true\";\n  const visible = rect.width > 0 && rect.height > 0 && style.visibility !== \"hidden\" && style.display !== \"none\";\n  if (disabled || !visible) return { ok: false, reason: \"element_not_actionable\", selector, disabled, visible, rect: { x: rect.x, y: rect.y, width: rect.width, height: rect.height } };\n  el.click();\n  return { ok: true, selector, tag: el.tagName, text: (el.innerText || el.value || \"\").slice(0, 120), rect: { x: rect.x, y: rect.y, width: rect.width, height: rect.height } };\n})()";
		JsonObject eval = await EvaluateAsync(port, targetId, expression, targetUrlContains, targetTitleContains);
		RequireCdpOk(eval, -32110, "CDP selector click failed for '" + selector + "'.");
		if (waitAfterMs > 0)
		{
			await Task.Delay(waitAfterMs);
		}
		JsonObject jsonObject = await ScreenshotAsync(port, targetId, fullPage: false, targetUrlContains, targetTitleContains);
		return new JsonObject
		{
			["status"] = "browser_selector_clicked",
			["port"] = port,
			["targetId"] = targetId,
			["targetUrlContains"] = targetUrlContains,
			["targetTitleContains"] = targetTitleContains,
			["selector"] = selector,
			["beforeScreenshot"] = before.DeepClone(),
			["afterScreenshot"] = jsonObject.DeepClone(),
			["cdpEval"] = eval.DeepClone(),
			["timestamp_utc"] = DateTime.UtcNow.ToString("o")
		};
	}

	public static async Task<JsonObject> TypeSelectorAsync(int port, string targetId, string targetUrlContains, string targetTitleContains, string selector, string text, int waitAfterMs)
	{
		JsonObject before = await ScreenshotAsync(port, targetId, fullPage: false, targetUrlContains, targetTitleContains);
		string value = JsonSerializer.Serialize(selector);
		string value2 = JsonSerializer.Serialize(text);
		string expression = $"(() => {{\n  const selector = {value};\n  const value = {value2};\n  const el = document.querySelector(selector);\n  if (!el) return {{ ok: false, reason: \"selector_not_found\", selector }};\n  el.scrollIntoView({{ block: \"center\", inline: \"center\" }});\n  el.focus();\n  el.value = value;\n  el.dispatchEvent(new Event(\"input\", {{ bubbles: true }}));\n  el.dispatchEvent(new Event(\"change\", {{ bubbles: true }}));\n  const rect = el.getBoundingClientRect();\n  return {{ ok: true, selector, tag: el.tagName, textLength: value.length, rect: {{ x: rect.x, y: rect.y, width: rect.width, height: rect.height }} }};\n}})()";
		JsonObject eval = await EvaluateAsync(port, targetId, expression, targetUrlContains, targetTitleContains);
		RequireCdpOk(eval, -32111, "CDP selector type failed for '" + selector + "'.");
		if (waitAfterMs > 0)
		{
			await Task.Delay(waitAfterMs);
		}
		JsonObject jsonObject = await ScreenshotAsync(port, targetId, fullPage: false, targetUrlContains, targetTitleContains);
		return new JsonObject
		{
			["status"] = "browser_selector_typed",
			["port"] = port,
			["targetId"] = targetId,
			["targetUrlContains"] = targetUrlContains,
			["targetTitleContains"] = targetTitleContains,
			["selector"] = selector,
			["textLength"] = text.Length,
			["textSha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))),
			["beforeScreenshot"] = before.DeepClone(),
			["afterScreenshot"] = jsonObject.DeepClone(),
			["cdpEval"] = eval.DeepClone(),
			["timestamp_utc"] = DateTime.UtcNow.ToString("o")
		};
	}

	public static async Task<JsonObject> QaScanAsync(int port, string targetId, string targetUrlContains, string targetTitleContains, bool fullPage)
	{
		JsonObject screenshot = await ScreenshotAsync(port, targetId, fullPage, targetUrlContains, targetTitleContains);
		string expression = "(() => {\n  const candidates = [...document.querySelectorAll(\"button,input,textarea,select,a,[role=button],[tabindex]\")].slice(0, 500);\n  const issues = [];\n  const elements = candidates.map((el, index) => {\n    const rect = el.getBoundingClientRect();\n    const style = getComputedStyle(el);\n    const text = (el.innerText || el.value || el.getAttribute(\"aria-label\") || el.getAttribute(\"title\") || \"\").trim();\n    const visible = rect.width > 0 && rect.height > 0 && style.display !== \"none\" && style.visibility !== \"hidden\";\n    const disabled = !!el.disabled || el.getAttribute(\"aria-disabled\") === \"true\";\n    if (visible && (rect.width < 24 || rect.height < 18)) issues.push({ type: \"tiny_click_target\", index, text: text.slice(0, 80), rect: { x: rect.x, y: rect.y, width: rect.width, height: rect.height } });\n    if (visible && text && style.overflow === \"hidden\" && el.scrollWidth > el.clientWidth + 2) issues.push({ type: \"possible_text_overflow\", index, text: text.slice(0, 80), scrollWidth: el.scrollWidth, clientWidth: el.clientWidth });\n    return { index, tag: el.tagName, role: el.getAttribute(\"role\") || \"\", text: text.slice(0, 120), visible, disabled, rect: { x: rect.x, y: rect.y, width: rect.width, height: rect.height } };\n  });\n  return { url: location.href, title: document.title, viewport: { width: innerWidth, height: innerHeight }, elementCount: elements.length, issueCount: issues.length, elements, issues };\n})()";
		JsonObject jsonObject = await EvaluateAsync(port, targetId, expression, targetUrlContains, targetTitleContains);
		int num = TryReadCdpResultInt(jsonObject, "issueCount");
		return new JsonObject
		{
			["status"] = "browser_qa_scanned",
			["port"] = port,
			["targetId"] = targetId,
			["targetUrlContains"] = targetUrlContains,
			["targetTitleContains"] = targetTitleContains,
			["screenshot"] = screenshot.DeepClone(),
			["domSummary"] = jsonObject.DeepClone(),
			["issueCount"] = num,
			["requiresAttention"] = num > 0,
			["timestamp_utc"] = DateTime.UtcNow.ToString("o")
		};
	}

	private static int TryReadCdpResultInt(JsonObject eval, string property)
	{
		try
		{
			JsonObject jsonObject = eval["cdpResponse"]?["result"]?["result"]?["value"]?.AsObject();
			if (jsonObject != null && jsonObject[property] is JsonValue jsonValue && jsonValue.TryGetValue<int>(out var value))
			{
				return value;
			}
		}
		catch
		{
		}
		return 0;
	}

	private static void RequireCdpOk(JsonObject eval, int errorCode, string defaultMessage)
	{
		JsonObject jsonObject = eval["cdpResponse"]?["result"]?["result"]?["value"]?.AsObject();
		bool value = default(bool);
		if (jsonObject != null && jsonObject.TryGetPropertyValue("ok", out JsonNode jsonNode) && jsonNode is JsonValue jsonValue && jsonValue.TryGetValue<bool>(out value) && value)
		{
			return;
		}
		string value2 = jsonObject?["reason"]?.GetValue<string>();
		string value3 = jsonObject?["selector"]?.GetValue<string>();
		string message = (string.IsNullOrWhiteSpace(value2) ? defaultMessage : $"{defaultMessage} reason={value2}; selector={value3}");
		throw new McpException(errorCode, message);
	}

	private static async Task<bool> WaitForCdpAsync(int port, TimeSpan timeout)
	{
		DateTime deadline = DateTime.UtcNow + timeout;
		while (DateTime.UtcNow < deadline)
		{
			try
			{
				using HttpResponseMessage httpResponseMessage = await Client.GetAsync($"http://127.0.0.1:{port}/json/version");
				if (httpResponseMessage.IsSuccessStatusCode)
				{
					return true;
				}
			}
			catch
			{
			}
			await Task.Delay(250);
		}
		return false;
	}

	private static string? FindBrowser(string browser)
	{
		string text = browser.Trim().ToLowerInvariant() switch
		{
			"google chrome" => "chrome", 
			"microsoft edge" => "edge", 
			"msedge" => "edge", 
			"brave browser" => "brave", 
			_ => browser.Trim().ToLowerInvariant(), 
		};
		string[] source = ((text == "chrome") ? new string[2] { "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe", "C:\\Program Files (x86)\\Google\\Chrome\\Application\\chrome.exe" } : ((!(text == "brave")) ? new string[2] { "C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe", "C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe" } : new string[3]
		{
			"C:\\Program Files\\BraveSoftware\\Brave-Browser\\Application\\brave.exe",
			"C:\\Program Files (x86)\\BraveSoftware\\Brave-Browser\\Application\\brave.exe",
			Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BraveSoftware\\Brave-Browser\\Application\\brave.exe")
		}));
		return source.FirstOrDefault(File.Exists);
	}

	private static async Task<string> GetTargetWebSocketAsync(int port, string targetId, string targetUrlContains = "", string targetTitleContains = "")
	{
		using JsonDocument jsonDocument = JsonDocument.Parse(await Client.GetStringAsync($"http://127.0.0.1:{port}/json/list"));
		JsonElement? jsonElement = null;
		JsonElement? jsonElement2 = null;
		JsonElement? jsonElement3 = null;
		foreach (JsonElement item in jsonDocument.RootElement.EnumerateArray())
		{
			JsonElement value;
			string text = (item.TryGetProperty("type", out value) ? value.GetString() : "");
			JsonElement value2;
			string text2 = (item.TryGetProperty("id", out value2) ? value2.GetString() : "");
			if (!string.IsNullOrWhiteSpace(targetId) && text2 == targetId && item.TryGetProperty("webSocketDebuggerUrl", out var value3) && !string.IsNullOrWhiteSpace(value3.GetString()))
			{
				return value3.GetString();
			}
			if (string.IsNullOrWhiteSpace(targetId) && text == "page" && item.TryGetProperty("webSocketDebuggerUrl", out var value4) && !string.IsNullOrWhiteSpace(value4.GetString()))
			{
				jsonElement.GetValueOrDefault();
				if (!jsonElement.HasValue)
				{
					JsonElement value5 = item.Clone();
					jsonElement = value5;
				}
				JsonElement value6;
				string url = (item.TryGetProperty("url", out value6) ? (value6.GetString() ?? "") : "");
				JsonElement value7;
				string title = (item.TryGetProperty("title", out value7) ? (value7.GetString() ?? "") : "");
				if (TargetMatches(url, title, targetUrlContains, targetTitleContains))
				{
					jsonElement2 = item.Clone();
				}
				if (!IsInternalBrowserUrl(url))
				{
					jsonElement3 = item.Clone();
				}
			}
		}
		JsonElement? jsonElement4 = jsonElement2 ?? jsonElement3 ?? jsonElement;
		if (jsonElement4.HasValue && jsonElement4.Value.TryGetProperty("webSocketDebuggerUrl", out var value8) && !string.IsNullOrWhiteSpace(value8.GetString()))
		{
			return value8.GetString();
		}
		throw new McpException(-32102, "No matching CDP page target with websocket debugger URL was found.");
	}

	private static bool TargetMatches(string url, string title, string targetUrlContains, string targetTitleContains)
	{
		if (string.IsNullOrWhiteSpace(targetUrlContains) && string.IsNullOrWhiteSpace(targetTitleContains))
		{
			return false;
		}
		bool num = string.IsNullOrWhiteSpace(targetUrlContains) || url.Contains(targetUrlContains, StringComparison.OrdinalIgnoreCase);
		bool flag = string.IsNullOrWhiteSpace(targetTitleContains) || title.Contains(targetTitleContains, StringComparison.OrdinalIgnoreCase);
		return num && flag;
	}

	private static bool IsInternalBrowserUrl(string url)
	{
		if (!url.StartsWith("edge://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("chrome://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("devtools://", StringComparison.OrdinalIgnoreCase))
		{
			return url.Equals("about:blank", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	private static async Task<JsonNode?> SendCommandAsync(string websocketUrl, string method, JsonObject parameters)
	{
		using ClientWebSocket ws = new ClientWebSocket();
		await ws.ConnectAsync(new Uri(websocketUrl), CancellationToken.None);
		int id = 1;
		JsonObject jsonObject = new JsonObject
		{
			["id"] = id,
			["method"] = method,
			["params"] = parameters
		};
		byte[] bytes = Encoding.UTF8.GetBytes(jsonObject.ToJsonString(ProgramJson.Options));
		await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
		while (ws.State == WebSocketState.Open)
		{
			JsonNode node = JsonNode.Parse(await ReceiveTextAsync(ws));
			if (node != null && node["id"]?.GetValue<int>() == id)
			{
				await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
				return node;
			}
		}
		throw new McpException(-32103, "CDP websocket closed before command response.");
	}

	private static async Task<string> ReceiveTextAsync(ClientWebSocket ws)
	{
		using MemoryStream ms = new MemoryStream();
		byte[] buffer = new byte[8192];
		WebSocketReceiveResult webSocketReceiveResult;
		do
		{
			webSocketReceiveResult = await ws.ReceiveAsync(buffer, CancellationToken.None);
			ms.Write(buffer, 0, webSocketReceiveResult.Count);
		}
		while (!webSocketReceiveResult.EndOfMessage);
		return Encoding.UTF8.GetString(ms.ToArray());
	}
}
