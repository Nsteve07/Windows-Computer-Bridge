using System.Text.Json.Nodes;

namespace WindowsComputerBridge;

internal sealed record WindowEnsureResult(ActiveWindowInfo Window, JsonObject Payload, ScreenCaptureResult Capture);
