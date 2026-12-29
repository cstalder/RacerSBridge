# Racer S Bridge

Connect your Kettler Racer S to Rouvy as an FTMS smart trainer. The Windows application reads power and cadence over Bluetooth and exposes the trainer through DIRCON. In Rouvy, select **Racer S Virtual** under **Smart trainer**.

Read the [safety and liability notice](DISCLAIMER.md) before riding. With **Allow writes** enabled, simulator commands can change bike resistance. The app asks you to accept the notice on first use and whenever its text changes.

## Build and run

Use Windows x64 and a .NET SDK that supports .NET 10. The NuGet configuration expects the BleBridge.Libraries checkout alongside this repository. Build that solution in Release first to generate its preview packages in artifacts/packages.

```powershell
dotnet build RacerSBridge.sln -c Release
dotnet test tests/RacerSBridge.Tests -c Release
dotnet run --project src/RacerSBridge.csproj
```

## Logs

Each application session writes a complete UTF-8 log file to `%LOCALAPPDATA%\RacerSBridge\Logs`. The filename includes the session start time, and every journal line includes a local date and time.

## Version and MSI release

The application version is set in `src/RacerSBridge.csproj` with the `Version` property. To release a version, update that value, commit and push the change, then push the matching tag such as `v1.0.0`. GitHub Actions checks that the tag matches the project version, runs the unit tests, publishes a self-contained Windows x64 build, creates an MSI, and attaches it to a GitHub Release. The MSI is named `RacerSBridge-vX.Y.Z-x64.msi`; the release page also includes a direct **Download Racer S Bridge** link. The MSI upgrades an existing installation and rejects downgrades.

At startup, Racer S Bridge checks the latest public GitHub Release. If a newer version exists, the app shows a link to the release page where its MSI can be downloaded. The check has a five-second timeout and does not block the app when GitHub is unreachable.

The connection window lists the connected physical bike and its readable identity, connected simulator clients with their IP addresses, and the virtual services each client has subscribed to. The bridge exposes Indoor Bike Data (`0x2AD2`) through FTMS (`0x1826`), Cycling Power Measurement (`0x2A63`) through Cycling Power (`0x1818`), and cadence-only CSC Measurement (`0x2A5B`) through Cycling Speed and Cadence (`0x1816`).

## Develop the application and BLE libraries together

Keep the RacerSBridge and BleBridge.Libraries checkouts side by side. Open RacerSBridge.Dev.slnx in Visual Studio, select Debug and start RacerSBridge. You can edit the BLE projects directly and step into their source with the debugger. Debug builds automatically reference the adjacent library sources when present. Release builds of RacerSBridge.sln consume the versioned NuGet package. To test the package in Debug from the CLI, pass -p:UseLocalBleLibraries=false.
