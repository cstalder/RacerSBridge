# Racer S Bridge

Connect your Kettler Racer S to Rouvy as an FTMS smart trainer. The Windows application reads power and cadence over Bluetooth and exposes the trainer through DIRCON. In Rouvy, select **Racer S Virtual** under **Smart trainer**.

## Build and run

Use Windows x64 and a .NET SDK that supports .NET 10. The NuGet configuration expects the BleBridge.Libraries checkout alongside this repository. Build that solution in Release first to generate its preview packages in artifacts/packages.

```powershell
dotnet build RacerSBridge.sln -c Release
dotnet test tests/RacerSBridge.Tests -c Release
dotnet run --project src/RacerSBridge.csproj
```

## Logs

Each application session writes a complete UTF-8 log file to `%LOCALAPPDATA%\RacerSBridge\Logs`. The filename includes the session start time.
