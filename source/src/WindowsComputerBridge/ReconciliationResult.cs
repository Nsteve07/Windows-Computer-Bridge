using System.Text.Json.Nodes;

namespace WindowsComputerBridge;

internal sealed record ReconciliationResult(JsonObject Payload, WindowEnsureResult Recovery);
