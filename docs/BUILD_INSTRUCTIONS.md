# Build Instructions

Requirements:
- Windows 11 or compatible Windows version.
- .NET SDK supporting net10.0-windows10.0.26100.0.
- Windows SDK 10.0.26100.0 or compatible.

Build:
1. Open PowerShell at the package root.
2. Run: dotnet restore source/src/WindowsComputerBridge/WindowsComputerBridge.csproj
3. Run: dotnet build source/src/WindowsComputerBridge/WindowsComputerBridge.csproj -c Release

Publish example:
dotnet publish source/src/WindowsComputerBridge/WindowsComputerBridge.csproj -c Release -r win-x64 --self-contained false -o artifacts/publish-win-x64
