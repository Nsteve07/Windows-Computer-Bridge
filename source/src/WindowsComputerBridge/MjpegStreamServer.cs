using System;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace WindowsComputerBridge;

internal static class MjpegStreamServer
{
	private static readonly object Gate = new object();

	private static HttpListener? _listener;

	private static CancellationTokenSource? _cts;

	private static Task? _loop;

	private static Task? _captureLoop;

	private static int _fps;

	private static int _semanticIntervalMs;

	private static int _port;

	private static DateTime _startedUtc;

	private static long _frameId;

	private static byte[]? _lastFramePng;

	private static string _lastFrameSha256 = "";

	private static string _lastFrameUtc = "";

	private static string _captureBackend = "auto";

	private static string _lastEffectiveCaptureBackend = "";

	private static bool _allowCaptureFallback = true;

	private static bool _lastCaptureFallbackUsed;

	private static long _lastCaptureLatencyMs;

	private static JsonObject? _lastCaptureBounds;

	public static string? CurrentUrl { get; private set; }

	public static JsonObject Start(int preferredPort, int fps, int semanticIntervalMs, string captureBackend, bool allowCaptureFallback)
	{
		lock (Gate)
		{
			if (_listener != null && CurrentUrl != null)
			{
				return Status("stream_already_running");
			}
			_fps = fps;
			_semanticIntervalMs = semanticIntervalMs;
			_port = FindAvailablePort(preferredPort);
			_startedUtc = DateTime.UtcNow;
			_frameId = 0L;
			_lastFramePng = null;
			_lastFrameSha256 = "";
			_lastFrameUtc = "";
			_captureBackend = ScreenCapture.NormalizeBackend(captureBackend);
			_lastEffectiveCaptureBackend = "";
			_allowCaptureFallback = allowCaptureFallback;
			_lastCaptureFallbackUsed = false;
			_lastCaptureLatencyMs = 0L;
			_lastCaptureBounds = null;
			CurrentUrl = $"http://127.0.0.1:{_port}/";
			_cts = new CancellationTokenSource();
			_listener = new HttpListener();
			_listener.Prefixes.Add(CurrentUrl);
			_listener.Start();
			SemanticPerceptionLoop.Start(semanticIntervalMs);
			_loop = Task.Run(() => AcceptLoopAsync(_listener, _cts.Token));
			_captureLoop = Task.Run(() => CaptureLoopAsync(_cts.Token));
			return Status("stream_started");
		}
	}

	public static JsonObject Stop()
	{
		lock (Gate)
		{
			SemanticPerceptionLoop.Stop();
			if (_listener == null)
			{
				return new JsonObject
				{
					["status"] = "stream_was_not_running",
					["stopped"] = false
				};
			}
			_cts?.Cancel();
			_listener.Stop();
			_listener.Close();
			_listener = null;
			_cts?.Dispose();
			_cts = null;
			CurrentUrl = null;
			_loop = null;
			_captureLoop = null;
			return new JsonObject
			{
				["status"] = "stream_stopped",
				["stopped"] = true
			};
		}
	}

	public static byte[]? GetLatestFrameBytes()
	{
		lock (Gate)
		{
			return _lastFramePng;
		}
	}

	public static JsonObject Status(string status)
	{
		lock (Gate)
		{
			bool flag = _listener != null && CurrentUrl != null;
			string text = CurrentUrl ?? "";
			JsonObject obj = new JsonObject
			{
				["status"] = status,
				["running"] = flag,
				["transport"] = "mjpeg+json",
				["base_url"] = text,
				["viewer_url"] = text,
				["stream_url"] = (flag ? (text + "stream.mjpg") : null),
				["latest_frame_url"] = (flag ? (text + "latest-frame") : null),
				["semantic_state_url"] = (flag ? (text + "semantic-state") : null),
				["health_url"] = (flag ? (text + "health") : null),
				["fps"] = _fps,
				["semantic_interval_ms"] = _semanticIntervalMs,
				["started_utc"] = (flag ? _startedUtc.ToString("o") : null),
				["uptime_ms"] = (flag ? ((long)(DateTime.UtcNow - _startedUtc).TotalMilliseconds) : 0),
				["capture_backend"] = _captureBackend,
				["effective_capture_backend"] = (string.IsNullOrWhiteSpace(_lastEffectiveCaptureBackend) ? null : _lastEffectiveCaptureBackend),
				["allow_capture_fallback"] = _allowCaptureFallback,
				["last_capture_fallback_used"] = _lastCaptureFallbackUsed,
				["last_capture_latency_ms"] = _lastCaptureLatencyMs,
				["capture_backends"] = ScreenCapture.BackendsJson()
			};
			JsonObject obj2 = new JsonObject
			{
				["frame_id"] = _frameId,
				["timestamp_utc"] = (string.IsNullOrWhiteSpace(_lastFrameUtc) ? null : _lastFrameUtc),
				["sha256"] = (string.IsNullOrWhiteSpace(_lastFrameSha256) ? null : _lastFrameSha256)
			};
			byte[]? lastFramePng = _lastFramePng;
			obj2["bytes"] = ((lastFramePng != null) ? lastFramePng.Length : 0);
			obj2["bounds"] = _lastCaptureBounds?.DeepClone();
			obj["latest_frame"] = obj2;
			obj["semantic_loop"] = SemanticPerceptionLoop.StatusJson();
			return obj;
		}
	}

	private static async Task AcceptLoopAsync(HttpListener listener, CancellationToken token)
	{
		while (!token.IsCancellationRequested)
		{
			try
			{
				HttpListenerContext context = await listener.GetContextAsync();
				Task.Run(() => HandleRequestAsync(context, token), token);
			}
			catch when (token.IsCancellationRequested)
			{
				break;
			}
			catch (Exception ex)
			{
				AuditLog.Write("stream_error", new
				{
					error = ex.Message
				});
			}
		}
	}

	private static async Task CaptureLoopAsync(CancellationToken token)
	{
		TimeSpan delay = TimeSpan.FromMilliseconds(1000.0 / (double)Math.Max(1, _fps));
		while (!token.IsCancellationRequested)
		{
			try
			{
				CaptureFramePng();
			}
			catch (Exception ex)
			{
				AuditLog.Write("stream_capture_error", new
				{
					error = ex.Message
				});
			}
			try
			{
				await Task.Delay(delay, token);
			}
			catch when (token.IsCancellationRequested)
			{
				break;
			}
		}
	}

	private static async Task HandleRequestAsync(HttpListenerContext context, CancellationToken token)
	{
		try
		{
			string text = context.Request.Url?.AbsolutePath.TrimEnd('/') ?? "";
			if (text.Length == 0)
			{
				await WriteResponseAsync(context, "text/html; charset=utf-8", ViewerHtml(), token);
				return;
			}
			if (text.Equals("/stream", StringComparison.OrdinalIgnoreCase) || text.Equals("/stream.mjpg", StringComparison.OrdinalIgnoreCase))
			{
				await ServeStreamAsync(context, token);
				return;
			}
			if (text.Equals("/latest-frame", StringComparison.OrdinalIgnoreCase))
			{
				byte[] bytes = CaptureFramePng();
				await WriteBytesAsync(context, "image/png", bytes, token);
				return;
			}
			if (text.Equals("/semantic-state", StringComparison.OrdinalIgnoreCase))
			{
				await WriteResponseAsync(context, "application/json; charset=utf-8", SemanticPerceptionLoop.LatestJson(), token);
				return;
			}
			if (text.Equals("/health", StringComparison.OrdinalIgnoreCase))
			{
				await WriteResponseAsync(context, "application/json; charset=utf-8", Status("ok").ToJsonString(ProgramJson.Options), token);
				return;
			}
			context.Response.StatusCode = 404;
			await WriteResponseAsync(context, "text/plain; charset=utf-8", "not found", token);
		}
		catch (Exception ex)
		{
			context.Response.StatusCode = 500;
			await WriteResponseAsync(context, "application/json; charset=utf-8", new JsonObject { ["error"] = ex.Message }.ToJsonString(ProgramJson.Options), token);
		}
	}

	private static async Task ServeStreamAsync(HttpListenerContext context, CancellationToken token)
	{
		context.Response.ContentType = "multipart/x-mixed-replace; boundary=frame";
		context.Response.SendChunked = true;
		TimeSpan delay = TimeSpan.FromMilliseconds(1000.0 / (double)Math.Max(1, _fps));
		try
		{
			while (!token.IsCancellationRequested)
			{
				byte[] bytes = CaptureFramePng();
				byte[] bytes2 = Encoding.ASCII.GetBytes($"--frame\r\nContent-Type: image/png\r\nX-Frame-Id: {_frameId}\r\nX-Frame-Sha256: {_lastFrameSha256}\r\nContent-Length: {bytes.Length}\r\n\r\n");
				await context.Response.OutputStream.WriteAsync(bytes2, token);
				await context.Response.OutputStream.WriteAsync(bytes, token);
				await context.Response.OutputStream.WriteAsync(Encoding.ASCII.GetBytes("\r\n"), token);
				await context.Response.OutputStream.FlushAsync(token);
				await Task.Delay(delay, token);
			}
		}
		catch
		{
		}
		finally
		{
			try
			{
				context.Response.Close();
			}
			catch
			{
			}
		}
	}

	private static byte[] CaptureFramePng()
	{
		CapturePngFrame capturePngFrame = ScreenCapture.CapturePngBytes(_captureBackend, _allowCaptureFallback);
		string lastFrameSha = Convert.ToHexString(SHA256.HashData(capturePngFrame.Bytes));
		lock (Gate)
		{
			_frameId++;
			_lastFramePng = capturePngFrame.Bytes;
			_lastFrameSha256 = lastFrameSha;
			_lastFrameUtc = DateTime.UtcNow.ToString("o");
			_lastEffectiveCaptureBackend = capturePngFrame.Backend;
			_lastCaptureFallbackUsed = capturePngFrame.FallbackUsed;
			_lastCaptureLatencyMs = capturePngFrame.LatencyMs;
			_lastCaptureBounds = capturePngFrame.BoundsJson;
		}
		return capturePngFrame.Bytes;
	}

	private static async Task WriteResponseAsync(HttpListenerContext context, string contentType, string text, CancellationToken token)
	{
		byte[] bytes = Encoding.UTF8.GetBytes(text);
		await WriteBytesAsync(context, contentType, bytes, token);
	}

	private static async Task WriteBytesAsync(HttpListenerContext context, string contentType, byte[] bytes, CancellationToken token)
	{
		context.Response.ContentType = contentType;
		context.Response.ContentLength64 = bytes.Length;
		context.Response.Headers["Cache-Control"] = "no-store";
		await context.Response.OutputStream.WriteAsync(bytes, token);
		context.Response.Close();
	}

	private static string ViewerHtml()
	{
		return "<!doctype html>\n<html>\n<head>\n  <meta charset=\"utf-8\">\n  <meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n  <title>WindowsComputerBridge E0 Live Eyes</title>\n  <style>\n    :root { color-scheme: dark light; font-family: \"Segoe UI\", system-ui, sans-serif; background: #101114; color: #f5f7fb; }\n    body { margin: 0; display: grid; grid-template-columns: minmax(0, 1fr) 420px; min-height: 100vh; }\n    main { display: grid; place-items: center; background: #050609; overflow: hidden; }\n    img { max-width: 100%; max-height: 100vh; object-fit: contain; }\n    aside { border-left: 1px solid rgba(255,255,255,.12); padding: 16px; background: rgba(18,20,26,.86); backdrop-filter: blur(18px); overflow: auto; }\n    h1 { margin: 0 0 10px; font-size: 18px; font-weight: 650; }\n    .row { display: flex; justify-content: space-between; gap: 12px; padding: 6px 0; border-bottom: 1px solid rgba(255,255,255,.08); }\n    .key { color: #9aa4b2; }\n    pre { white-space: pre-wrap; word-break: break-word; font-size: 12px; line-height: 1.4; color: #d8dee9; }\n  </style>\n</head>\n<body>\n  <main><img src=\"/stream.mjpg\" alt=\"Live Windows stream\"></main>\n  <aside>\n    <h1>E0 Live System-Wide Eyes</h1>\n    <div id=\"stats\"></div>\n    <pre id=\"state\"></pre>\n  </aside>\n  <script>\n    async function tick() {\n      try {\n        const [health, state] = await Promise.all([\n          fetch('/health', { cache: 'no-store' }).then(r => r.json()),\n          fetch('/semantic-state', { cache: 'no-store' }).then(r => r.json())\n        ]);\n        document.getElementById('stats').innerHTML = [\n          ['status', health.status],\n          ['fps', health.fps],\n          ['semantic ms', health.semantic_interval_ms],\n          ['frame', health.latest_frame?.frame_id ?? 0],\n          ['semantic frames', health.semantic_loop?.frames ?? 0],\n          ['active', state.active_window?.process ?? '']\n        ].map(([k,v]) => `<div class=\"row\"><span class=\"key\">${k}</span><span>${v}</span></div>`).join('');\n        document.getElementById('state').textContent = JSON.stringify(state, null, 2);\n      } catch (err) {\n        document.getElementById('state').textContent = String(err);\n      }\n    }\n    setInterval(tick, 500);\n    tick();\n  </script>\n</body>\n</html>";
	}

	private static int FindAvailablePort(int preferredPort)
	{
		for (int i = preferredPort; i < preferredPort + 100; i++)
		{
			try
			{
				using TcpListener tcpListener = new TcpListener(IPAddress.Loopback, i);
				tcpListener.Start();
				tcpListener.Stop();
				return i;
			}
			catch
			{
			}
		}
		throw new McpException(-32010, "No available localhost port for stream.");
	}
}
