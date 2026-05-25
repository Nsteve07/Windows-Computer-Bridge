namespace WindowsComputerBridge;

public sealed class LocalPerceptionOptions
{
	public bool IncludeOcr { get; init; } = true;

	public bool AllowBackgroundOcr { get; init; }

	public int BackgroundOcrMinIntervalMs { get; init; } = 5000;

	public static LocalPerceptionOptions Full { get; } = new LocalPerceptionOptions();

	public static LocalPerceptionOptions LiveLoop { get; } = new LocalPerceptionOptions
	{
		IncludeOcr = false,
		AllowBackgroundOcr = true,
		BackgroundOcrMinIntervalMs = 5000
	};
}
