using System.Text.Json.Nodes;

namespace WindowsComputerBridge;

internal sealed record CapturePngFrame(byte[] Bytes, string Backend, bool FallbackUsed, long LatencyMs, JsonObject BoundsJson);
