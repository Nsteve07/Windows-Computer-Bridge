using System.IO;
using System.Text;
using System.Text.Json;

namespace WindowsComputerBridge;

internal static class PolicyStore
{
	public static BridgePolicy Load()
	{
		EnsurePolicyFile();
		return JsonSerializer.Deserialize<BridgePolicy>(File.ReadAllText(RuntimePaths.PolicyPath, Encoding.UTF8), ProgramJson.Options) ?? new BridgePolicy();
	}

	public static void EnsurePolicyFile()
	{
		if (!File.Exists(RuntimePaths.PolicyPath))
		{
			string contents = JsonSerializer.Serialize(new BridgePolicy(), ProgramJson.IndentedOptions);
			File.WriteAllText(RuntimePaths.PolicyPath, contents, Encoding.UTF8);
		}
	}
}
