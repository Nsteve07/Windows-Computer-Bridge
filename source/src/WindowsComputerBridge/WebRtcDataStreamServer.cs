using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using SIPSorcery.Net;

namespace WindowsComputerBridge;

internal static class WebRtcDataStreamServer
{
	private static readonly object Gate = new object();

	private static HttpListener? _listener;

	private static CancellationTokenSource? _cts;

	private static Task? _loop;

	private static int _fps;

	private static readonly List<RTCPeerConnection> Peers = new List<RTCPeerConnection>();

	public static string? CurrentUrl { get; private set; }

	public static JsonObject Start(int preferredPort, int fps)
	{
		lock (Gate)
		{
			if (_listener != null && CurrentUrl != null)
			{
				return new JsonObject
				{
					["status"] = "webrtc_stream_already_running",
					["url"] = CurrentUrl,
					["fps"] = _fps,
					["transport"] = "WebRTC DataChannel"
				};
			}
			_fps = fps;
			int value = FindAvailablePort(preferredPort);
			CurrentUrl = $"http://127.0.0.1:{value}/";
			_cts = new CancellationTokenSource();
			_listener = new HttpListener();
			_listener.Prefixes.Add($"http://127.0.0.1:{value}/");
			_listener.Start();
			_loop = Task.Run(() => AcceptLoopAsync(_listener, _cts.Token));
			return new JsonObject
			{
				["status"] = "webrtc_stream_started",
				["url"] = CurrentUrl,
				["fps"] = fps,
				["transport"] = "WebRTC DataChannel",
				["note"] = "Frames are downscaled JPEG images transported over WebRTC DataChannel and rendered to a browser img element."
			};
		}
	}

	public static JsonObject Stop()
	{
		lock (Gate)
		{
			RTCPeerConnection[] array = Peers.ToArray();
			foreach (RTCPeerConnection rTCPeerConnection in array)
			{
				try
				{
					rTCPeerConnection.close();
				}
				catch
				{
				}
			}
			Peers.Clear();
			if (_listener == null)
			{
				return new JsonObject
				{
					["status"] = "webrtc_stream_was_not_running",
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
			return new JsonObject
			{
				["status"] = "webrtc_stream_stopped",
				["stopped"] = true
			};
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
				AuditLog.Write("webrtc_stream_error", new
				{
					error = ex.Message
				});
			}
		}
	}

	private static async Task HandleRequestAsync(HttpListenerContext context, CancellationToken token)
	{
		try
		{
			string text = context.Request.Url?.AbsolutePath ?? "/";
			if (text.Equals("/", StringComparison.OrdinalIgnoreCase))
			{
				await WriteResponseAsync(context, "text/html; charset=utf-8", WebRtcViewerHtml(), token);
				return;
			}
			if (text.Equals("/status", StringComparison.OrdinalIgnoreCase))
			{
				await WriteResponseAsync(context, "application/json", new JsonObject
				{
					["status"] = "running",
					["fps"] = _fps,
					["peers"] = Peers.Count
				}.ToJsonString(ProgramJson.Options), token);
				return;
			}
			if (text.Equals("/offer", StringComparison.OrdinalIgnoreCase) && context.Request.HttpMethod == "POST")
			{
				using (StreamReader reader = new StreamReader(context.Request.InputStream, context.Request.ContentEncoding))
				{
					await WriteResponseAsync(context, "application/json", (await CreatePeerAnswerAsync(await reader.ReadToEndAsync(token), token)).ToJsonString(ProgramJson.Options), token);
					return;
				}
			}
			context.Response.StatusCode = 404;
			await WriteResponseAsync(context, "text/plain", "not found", token);
		}
		catch (Exception ex)
		{
			context.Response.StatusCode = 500;
			await WriteResponseAsync(context, "application/json", new JsonObject { ["error"] = ex.Message }.ToJsonString(ProgramJson.Options), token);
		}
	}

	private static async Task<JsonObject> CreatePeerAnswerAsync(string offerJson, CancellationToken token)
	{
		string sdp = (JsonNode.Parse(offerJson)?.AsObject() ?? throw new McpException(-32400, "Invalid WebRTC offer JSON."))["sdp"]?.GetValue<string>() ?? throw new McpException(-32401, "Offer missing sdp.");
		RTCPeerConnection pc = new RTCPeerConnection();
		lock (Gate)
		{
			Peers.Add(pc);
		}
		pc.onconnectionstatechange += delegate(RTCPeerConnectionState state)
		{
			AuditLog.Write("webrtc_connection_state", new
			{
				state = state.ToString()
			});
			if ((uint)state <= 2u)
			{
				lock (Gate)
				{
					Peers.Remove(pc);
				}
			}
		};
		pc.ondatachannel += delegate(RTCDataChannel dc)
		{
			AuditLog.Write("webrtc_datachannel_received", new
			{
				label = dc.label,
				state = dc.readyState.ToString()
			});
			Task.Run(() => SendWebRtcFramesAsync(dc, token), token);
		};
		SetDescriptionResultEnum setDescriptionResultEnum = pc.setRemoteDescription(new RTCSessionDescriptionInit
		{
			type = RTCSdpType.offer,
			sdp = sdp
		});
		if (setDescriptionResultEnum != SetDescriptionResultEnum.OK)
		{
			throw new McpException(-32402, $"setRemoteDescription failed: {setDescriptionResultEnum}");
		}
		RTCSessionDescriptionInit answer = pc.createAnswer();
		await pc.setLocalDescription(answer);
		await Task.Delay(500, token);
		return new JsonObject
		{
			["type"] = answer.type.ToString(),
			["sdp"] = answer.sdp
		};
	}

	private static async Task SendWebRtcFramesAsync(RTCDataChannel dc, CancellationToken token)
	{
		TimeSpan delay = TimeSpan.FromMilliseconds(1000.0 / (double)Math.Max(1, _fps));
		bool openLogged = false;
		while (!token.IsCancellationRequested && dc.readyState != RTCDataChannelState.closed)
		{
			try
			{
				if (dc.readyState != RTCDataChannelState.open)
				{
					await Task.Delay(100, token);
					continue;
				}
				if (!openLogged)
				{
					AuditLog.Write("webrtc_datachannel_open", new { dc.label });
					openLogged = true;
				}
				double captureMs;
				double encodeMs;
				byte[] inArray = CaptureSmallJpeg(out captureMs, out encodeMs);
				string message = new JsonObject
				{
					["type"] = "frame",
					["utc"] = DateTime.UtcNow.ToString("o"),
					["mime"] = "image/jpeg",
					["data"] = Convert.ToBase64String(inArray),
					["_metrics"] = new JsonObject
					{
						["capture_ms"] = captureMs,
						["encode_ms"] = encodeMs
					}
				}.ToJsonString(ProgramJson.Options);
				dc.send(message);
				await Task.Delay(delay, token);
			}
			catch (Exception ex)
			{
				AuditLog.Write("webrtc_frame_send_error", new
				{
					error = ex.Message
				});
				await Task.Delay(1000, token);
			}
		}
	}

	private static byte[] CaptureSmallJpeg(out double captureMs, out double encodeMs)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		CapturePngFrame capturePngFrame = ScreenCapture.CapturePngBytes("windows_graphics_capture");
		captureMs = stopwatch.Elapsed.TotalMilliseconds;
		stopwatch.Restart();
		using MemoryStream stream = new MemoryStream(capturePngFrame.Bytes);
		using Bitmap bitmap = (Bitmap)Image.FromStream(stream);
		int num = 720;
		double num2 = Math.Min(1.0, (double)num / (double)bitmap.Width);
		int width = Math.Max(1, (int)((double)bitmap.Width * num2));
		int height = Math.Max(1, (int)((double)bitmap.Height * num2));
		using Bitmap bitmap2 = new Bitmap(width, height);
		using (Graphics graphics = Graphics.FromImage(bitmap2))
		{
			graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
			graphics.DrawImage(bitmap, 0, 0, width, height);
		}
		using MemoryStream memoryStream = new MemoryStream();
		ImageCodecInfo encoder = ImageCodecInfo.GetImageEncoders().First((ImageCodecInfo x) => x.MimeType == "image/jpeg");
		using EncoderParameters encoderParameters = new EncoderParameters(1);
		encoderParameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 35L);
		bitmap2.Save(memoryStream, encoder, encoderParameters);
		encodeMs = stopwatch.Elapsed.TotalMilliseconds;
		return memoryStream.ToArray();
	}

	private static async Task WriteResponseAsync(HttpListenerContext context, string contentType, string text, CancellationToken token)
	{
		byte[] bytes = Encoding.UTF8.GetBytes(text);
		context.Response.ContentType = contentType;
		context.Response.ContentLength64 = bytes.Length;
		await context.Response.OutputStream.WriteAsync(bytes, token);
		context.Response.Close();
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
		throw new McpException(-32410, "No available localhost port for WebRTC stream.");
	}

	private static string WebRtcViewerHtml()
	{
		return "<!doctype html>\r\n<html>\r\n<head>\r\n  <meta charset=\"utf-8\">\r\n  <title>Windows Computer Bridge WebRTC Stream</title>\r\n  <style>\r\n    html, body { margin: 0; height: 100%; background: #111; color: #f5f5f5; font: 14px system-ui, Segoe UI, sans-serif; }\r\n    header { height: 44px; display: flex; align-items: center; gap: 16px; padding: 0 16px; background: rgba(255,255,255,.08); backdrop-filter: blur(16px); }\r\n    #status { color: #8ff0c8; }\r\n    img { width: 100vw; height: calc(100vh - 44px); object-fit: contain; display: block; }\r\n  </style>\r\n</head>\r\n<body>\r\n  <header><strong>Windows Computer Bridge</strong><span id=\"status\">connecting...</span></header>\r\n  <img id=\"frame\" alt=\"WebRTC desktop stream\">\r\n  <script>\r\n    const status = document.getElementById('status');\r\n    const frame = document.getElementById('frame');\r\n    async function waitIce(pc) {\r\n      if (pc.iceGatheringState === 'complete') return;\r\n      await new Promise(resolve => {\r\n        pc.addEventListener('icegatheringstatechange', () => {\r\n          if (pc.iceGatheringState === 'complete') resolve();\r\n        });\r\n      });\r\n    }\r\n    async function start() {\r\n      const pc = new RTCPeerConnection({ iceServers: [] });\r\n      const dc = pc.createDataChannel('screen');\r\n      dc.onopen = () => status.textContent = 'connected';\r\n      dc.onclose = () => status.textContent = 'closed';\r\n      dc.onerror = () => status.textContent = 'error';\r\n      dc.onmessage = ev => {\r\n        const msg = JSON.parse(ev.data);\r\n        if (msg.type === 'frame') {\r\n          frame.src = `data:${msg.mime};base64,${msg.data}`;\r\n          let metricsText = \"\";\r\n          if (msg._metrics) {\r\n            metricsText = ` [Cap: ${msg._metrics.capture_ms.toFixed(1)}ms | Enc: ${msg._metrics.encode_ms.toFixed(1)}ms]`;\r\n          }\r\n          status.textContent = `frame ${msg.utc}${metricsText}`;\r\n        }\r\n      };\r\n      const offer = await pc.createOffer();\r\n      await pc.setLocalDescription(offer);\r\n      await waitIce(pc);\r\n      const res = await fetch('/offer', {\r\n        method: 'POST',\r\n        headers: { 'content-type': 'application/json' },\r\n        body: JSON.stringify(pc.localDescription)\r\n      });\r\n      const answer = await res.json();\r\n      await pc.setRemoteDescription(answer);\r\n    }\r\n    start().catch(err => status.textContent = err.message);\r\n  </script>\r\n</body>\r\n</html>";
	}
}
