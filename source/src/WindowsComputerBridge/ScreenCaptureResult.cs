using System.Text.Json.Nodes;

namespace WindowsComputerBridge;

internal sealed record ScreenCaptureResult(string Path, string Sha256, long Bytes, JsonObject BoundsJson);
