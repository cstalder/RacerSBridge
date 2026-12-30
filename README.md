# Racer S Bridge

Racer S Bridge connects a Kettler Racer S bike to indoor cycling applications on Windows. It reads the bike’s measurements over Bluetooth Low Energy and exposes a virtual smart trainer through FTMS and DIRCON, so compatible apps can receive telemetry and control resistance.

## Getting started

Download the current Windows x64 installer from the [latest release](https://github.com/cstalder/RacerSBridge/releases/latest). Each release lists its features, compatibility results, and known limitations.

Read the [safety and liability notice](DISCLAIMER.md) before riding. With **Allow writes** enabled, simulator commands can change bike resistance. The app asks you to accept the notice on first use and whenever its text changes.

## Features

- Reads power, cadence, speed, and bike identity over Bluetooth Low Energy.
- Exposes FTMS and DIRCON services to cycling applications.
- Can pass simulator resistance targets to the bike when writes are enabled.
- Relays the bike’s left and right shift paddles to compatible applications when writes are enabled.

Racer S Bridge is an independent project and is not affiliated with or endorsed by Kettler, Rouvy, Zwift, or MyWhoosh.
