using System;

namespace WindowsComputerBridge;

internal sealed class McpException(int code, string message) : Exception(message)
{
	public int Code { get; } = code;
}
