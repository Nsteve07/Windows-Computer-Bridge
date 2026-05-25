using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WindowsComputerBridge;

internal static class Program
{
	private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		WriteIndented = false
	};

	public static async Task<int> Main(string[] args)
	{
		NativeMethods.EnableDpiAwareness();
		RuntimePaths.Ensure();
		PolicyStore.EnsurePolicyFile();
		int num = Array.FindIndex(args, (string x) => x.Equals("--input-sink", StringComparison.OrdinalIgnoreCase));
		if (num >= 0)
		{
			string outputPath = ((num + 1 < args.Length) ? args[num + 1] : Path.Combine(RuntimePaths.Root, "input-sink.txt"));
			int num2 = Array.FindIndex(args, (string x) => x.Equals("--input-sink-text", StringComparison.OrdinalIgnoreCase));
			string initialText = ((num2 >= 0 && num2 + 1 < args.Length) ? args[num2 + 1] : "");
			InputSink.Run(outputPath, initialText);
			return 0;
		}
		int num3 = Array.FindIndex(args, (string x) => x.Equals("--webrtc-server", StringComparison.OrdinalIgnoreCase));
		if (num3 >= 0)
		{
			int result;
			int preferredPort = ((num3 + 1 < args.Length && int.TryParse(args[num3 + 1], out result)) ? result : 8777);
			int result2;
			int fps = ((num3 + 2 < args.Length && int.TryParse(args[num3 + 2], out result2)) ? result2 : 3);
			Console.WriteLine(JsonSerializer.Serialize(WebRtcDataStreamServer.Start(preferredPort, fps), JsonOptions));
			CancellationTokenSource cts = new CancellationTokenSource();
			try
			{
				Console.CancelKeyPress += delegate(object? _, ConsoleCancelEventArgs eventArgs)
				{
					eventArgs.Cancel = true;
					cts.Cancel();
				};
				try
				{
					await Task.Delay(Timeout.InfiniteTimeSpan, cts.Token);
				}
				catch (OperationCanceledException)
				{
				}
				WebRtcDataStreamServer.Stop();
				return 0;
			}
			finally
			{
				if (cts != null)
				{
					((IDisposable)cts).Dispose();
				}
			}
		}
		if (args.Contains<string>("--self-test", StringComparer.OrdinalIgnoreCase))
		{
			SelfTestResult obj = await SelfTest.RunAsync();
			Console.WriteLine(JsonSerializer.Serialize(obj, JsonOptions));
			return (!obj.Success) ? 2 : 0;
		}
		if (args.Contains<string>("--version", StringComparer.OrdinalIgnoreCase))
		{
			Console.WriteLine(BridgeInfo.Version);
			return 0;
		}
		ObserverManager.StartObserving();
		await McpServer.RunAsync();
		return 0;
	}
}
