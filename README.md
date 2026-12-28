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

## Develop the application and BLE libraries together

Keep the RacerSBridge and BleBridge.Libraries checkouts side by side. Open RacerSBridge.Dev.slnx in Visual Studio, select Debug and start RacerSBridge. You can edit the BLE projects directly and step into their source with the debugger. Debug builds automatically reference the adjacent library sources when present. Release builds of RacerSBridge.sln consume the versioned NuGet package. To test the package in Debug from the CLI, pass -p:UseLocalBleLibraries=false.
