using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace WindowsComputerBridge;

internal sealed record SelfTestResult(bool Success, string PolicyPath, string LogDir, List<JsonObject> Checks);
