using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace WindowsComputerBridge;

internal static class SemanticPerceptionLoop
{
	private static readonly object Gate = new object();

	private static CancellationTokenSource? _cts;

	private static Task? _loop;

	private static JsonObject? _latestState;

	private static int _intervalMs;

	private static long _frames;

	private static long _failures;

	private static string _startedUtc = "";

	private static string _lastSuccessUtc = "";

	private static string _lastError = "";

	private static string _jsonlPath = "";

	public static void Start(int intervalMs)
	{
		lock (Gate)
		{
			if (_loop == null || _cts == null || _cts.IsCancellationRequested)
			{
				_intervalMs = intervalMs;
				_frames = 0L;
				_failures = 0L;
				_lastError = "";
				_startedUtc = DateTime.UtcNow.ToString("o");
				_lastSuccessUtc = "";
				_jsonlPath = Path.Combine(RuntimePaths.LogDir, $"semantic_state_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}.jsonl");
				_cts = new CancellationTokenSource();
				_loop = Task.Run(() => RunAsync(_cts.Token));
			}
		}
	}

	public static void Stop()
	{
		lock (Gate)
		{
			_cts?.Cancel();
			_cts?.Dispose();
			_cts = null;
			_loop = null;
		}
	}

	public static string LatestJson()
	{
		lock (Gate)
		{
			return (_latestState ?? new JsonObject
			{
				["status"] = "semantic_state_not_ready",
				["semantic_loop"] = StatusJson()
			}).ToJsonString(ProgramJson.Options);
		}
	}

	public static JsonObject StatusJson()
	{
		lock (Gate)
		{
			bool flag = _loop != null && _cts != null && !_cts.IsCancellationRequested;
			return new JsonObject
			{
				["running"] = flag,
				["interval_ms"] = _intervalMs,
				["frames"] = _frames,
				["failures"] = _failures,
				["started_utc"] = (string.IsNullOrWhiteSpace(_startedUtc) ? null : _startedUtc),
				["last_success_utc"] = (string.IsNullOrWhiteSpace(_lastSuccessUtc) ? null : _lastSuccessUtc),
				["last_error"] = (string.IsNullOrWhiteSpace(_lastError) ? null : _lastError),
				["semantic_state_jsonl"] = (string.IsNullOrWhiteSpace(_jsonlPath) ? null : _jsonlPath)
			};
		}
	}

	private static async Task RunAsync(CancellationToken token)
	{
		while (!token.IsCancellationRequested)
		{
			Stopwatch sw = Stopwatch.StartNew();
			try
			{
				JsonObject jsonObject = await LocalPerceptionEngine.PerceiveAsync(LocalPerceptionOptions.LiveLoop);
				jsonObject["semantic_loop"] = new JsonObject
				{
					["source"] = "local_uia_ocr_dirty_regions",
					["interval_ms"] = _intervalMs,
					["observation_only"] = true
				};
				lock (Gate)
				{
					_frames++;
					_latestState = jsonObject;
					_lastSuccessUtc = DateTime.UtcNow.ToString("o");
					_lastError = "";
				}
				await File.AppendAllTextAsync(_jsonlPath, jsonObject.ToJsonString(ProgramJson.Options) + Environment.NewLine, token);
			}
			catch (Exception ex)
			{
				lock (Gate)
				{
					_failures++;
					_lastError = ex.Message;
					_latestState = new JsonObject
					{
						["status"] = "semantic_state_error",
						["error"] = ex.Message,
						["timestamp_utc"] = DateTime.UtcNow.ToString("o")
					};
				}
				AuditLog.Write("semantic_perception_loop_error", new
				{
					error = ex.Message
				});
			}
			sw.Stop();
			int num = _intervalMs - (int)sw.ElapsedMilliseconds;
			if (num > 0)
			{
				try
				{
					await Task.Delay(num, token);
				}
				catch (OperationCanceledException)
				{
				}
			}
		}
	}
}
