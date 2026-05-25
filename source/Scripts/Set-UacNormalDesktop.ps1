# Set-UacNormalDesktop.ps1
# Requires Run as Administrator

$RegistryPath = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"
$Name = "PromptOnSecureDesktop"
$Value = 0

# Comprobar si existe la ruta (debería existir en Windows)
if (Test-Path $RegistryPath) {
    Set-ItemProperty -Path $RegistryPath -Name $Name -Value $Value
    Write-Host "UAC Secure Desktop desactivado exitosamente (PromptOnSecureDesktop = 0)." -ForegroundColor Green
} else {
    Write-Host "Error: No se encontró la ruta del registro." -ForegroundColor Red
}
