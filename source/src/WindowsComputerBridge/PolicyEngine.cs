using System;
using System.Linq;

namespace WindowsComputerBridge;

internal static class PolicyEngine
{
    public static void ValidateTarget(string processName, string windowTitle, BridgePolicy policy)
    {
        if (string.IsNullOrWhiteSpace(processName) && string.IsNullOrWhiteSpace(windowTitle))
        {
            return;
        }

        // 1. Process Level Zero-Trust (e.g. terminals, registry editors)
        if (!string.IsNullOrWhiteSpace(processName) && policy.BlockedProcesses != null)
        {
            if (policy.BlockedProcesses.Any(p => processName.Equals(p, StringComparison.OrdinalIgnoreCase)))
            {
                throw new McpException(-32000, $"Zero-Trust Policy Block: Interacción con el proceso restringido '{processName}' está terminantemente prohibida.");
            }
        }

        // 2. Title Level Zero-Trust (e.g. Password managers, Security prompts)
        if (!string.IsNullOrWhiteSpace(windowTitle))
        {
            if (policy.BlockedWindowTitleContains != null && policy.BlockedWindowTitleContains.Any(t => windowTitle.Contains(t, StringComparison.OrdinalIgnoreCase)))
            {
                throw new McpException(-32000, $"Zero-Trust Policy Block: La ventana destino contiene palabras clave restringidas. Acceso denegado.");
            }

            if (policy.SensitiveDomains != null && policy.SensitiveDomains.Any(d => windowTitle.Contains(d, StringComparison.OrdinalIgnoreCase)))
            {
                throw new McpException(-32000, $"Zero-Trust Policy Block: Riesgo crítico detectado. Interacción con dominio o consola sensible en '{windowTitle}' está bloqueada.");
            }
        }
    }
}
