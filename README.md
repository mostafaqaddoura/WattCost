# WattCost

**See what your Windows laptop or PC costs in electricity, live, from its own power sensors.**

Developed and owned by **Mostafa Qaddora**.

![The Live page: total power, today's and this month's cost, and the power of every part](docs/images/live.png)

## Why I built it

Electricity in Gaza is very expensive, so every kilowatt-hour counts. I wanted people here to be able to see how much
power their computer really uses, and to keep track of what it adds to their bill before the bill arrives.

WattCost reads the sensors that are already in the computer, so it needs no extra hardware and no paid subscription. You type
your own price per kWh in your own currency, and it does the rest.

It is useful in other places and situations too:

- Working from home, and wanting to know what the computer adds to the bill
- Running on a generator, solar panels or a shared line, where the watts matter as much as the cost
- Comparing games, programs, screen brightness or power plans
- Getting a warning when the device uses more power than you want
- Keeping a cost report for an office, a class or a client

## Features

- Live power and today's cost, on the dashboard and in a small desktop widget
- Power of each part, with averages, marked as measured or estimated
- Reports by hour, day and month, saved as PDF or Excel, and a button to delete old records
- Your own price per kWh, with any currency sign. Changing the sign never changes or converts the numbers
- A separate profile for every Windows user, so nobody's usage is added to someone else's
- Alerts for a daily cost, a power in watts, and sensor problems
- A guided calibration for laptops, which measures what has no sensor of its own
- Counts while plugged in and stops on battery
- Starts with Windows and stays beside the clock
- Updates itself when you choose **Update now**, and downloads only the files that changed
- English and Arabic, with a right-to-left layout, in light and dark themes

| Reports | Alerts |
|---|---|
| ![Energy and cost per day](docs/images/reports.png) | ![Daily cost limit and power limit](docs/images/alerts.png) |

The usage and cost figures in the pictures are sample data.

## Built with

C# and .NET 10, WinUI 3 (Windows App SDK), a Windows service connected to the app by a named pipe, SQLite,
LibreHardwareMonitor with the PawnIO driver, NVIDIA NVML, QuestPDF, ClosedXML, xUnit and Inno Setup.

## Where the numbers come from

| Part | Source |
|---|---|
| Processor and built-in graphics | The processor's energy counter, through the PawnIO driver |
| NVIDIA graphics | The NVIDIA driver (NVML) |
| AMD Radeon and Intel Arc graphics | LibreHardwareMonitor, best effort |
| Battery charging | The battery's own rate |
| Screen, motherboard, fans, drives | **No sensor.** Calibration, ENERGY STAR data, a typical value, or your own value |
| Voltage converters and fans under load | **No sensor.** A share of what the sensors report: 15%, or measured by calibration |
| Charger or power supply loss | An efficiency percentage you can change. 88% for laptops and 87% for PCs are typical values, not measured |

The calculation, once a second while plugged in:

```text
sensors  = processor + memory + graphics
inside   = sensors + sensors x load share + motherboard + screen + other devices + battery charging
wall     = inside / efficiency
energy   = wall x time,  cost = energy x price per kWh
```

No computer has a sensor for total power at the wall, so the total is a calculation and always comes with an error margin.
A plug-in power meter is the only way to check the total exactly.

### Comparing with HWiNFO

The Live page shows the average of every part. Press **Reset averages** and the clock button in HWiNFO's sensor window at
the same moment, wait a minute, and compare the Average columns. Averages also continue on battery.
Small differences remain, because the two programs read the sensors at different moments and HWiNFO usually every two
seconds instead of every second. Administrator rights make no difference: the WattCost service already has full access.
"Processor and built-in graphics" is HWiNFO's *CPU Package Power*, and "Memory" is *DRAM Power*.

### Calibration (laptops)

On battery, the battery reports what the whole laptop uses. Subtracting the processor, memory and graphics sensors leaves
the parts without one. You start it from **My device**, close heavy programs yourself, and unplug the charger. It takes
about 17 minutes: seven and a half at five brightness levels, then nine with the processor and graphics card at full load,
which show how much the voltage converters and fans add. The first four minutes of load only heat the laptop up, because
fans follow the temperature. On battery most laptops limit their total power, so fans can stay quieter than in a game on
the charger. Noisy runs are rejected.

It runs on a temporary copy of your power plan, at full performance, so a plan that limits the processor
does not affect it. Afterwards **My device** shows the averages of every step next to the battery's own sensor.

## What is counted

Usage counts while the device is connected to the wall, also when the battery is full. On battery, nothing is counted,
but the live readings and averages continue while the app is open. The total is then the battery sensor alone: the processor
and graphics sensors only show how it is split.
In a demanding game the battery can help the charger. That part is subtracted, because it is counted when it is charged again.
Time spent asleep is not counted, because sensors can't be read then.

### Profiles

Usage counts for the Windows user at the screen, also when another user is still signed in behind them. While the
sign-in screen waits, it counts for the last one. If you use the device through someone else's user, choose your own
profile in **Price and settings**: it is shown and counted until that user signs out. The price, the calibration and the
values on **My device** belong to the device, so they are shared.

## Privacy

Usage stays on the device, in `C:\ProgramData\WattCost`. The service shows each Windows user only their own usage.
Seeing another profile needs administrator approval. Two requests go out: the laptop's brand or screen size to
data.energystar.gov, and a version check to GitHub once a day. An update is downloaded from GitHub only when you choose
**Update now**.

## Install

Download the setup program from [Releases](https://github.com/mostafaqaddoura/WattCost/releases/latest). It is not signed with a paid certificate, so Windows shows an
"unknown publisher" warning. Compare the file with `SHA256SUMS.txt` if you want to be sure. It needs 64-bit Windows 10
version 1809 or later, installs a service named WattCost, and adds the PawnIO driver if it is missing.

### Updates

WattCost looks for a new version once a day. **Update now** downloads it, checks it and installs it after Windows asks for
your approval. The records and settings stay. Usually only the changed files are downloaded, a small part of the full
setup. When the installed files are older than the small update covers, it takes the full setup instead. Versions before
1.3.0 don't have this, so they need the setup program one last time.

## Build

Needs Windows and the .NET 10 SDK.

```powershell
dotnet test --project tests/WattCost.Tests
dotnet build WattCost.slnx -p:Platform=x64
.\build.ps1 -Installer     # also needs Inno Setup 6
```

Keep the project in a short path such as `C:\src\WattCost`: the WinUI build tools fail beyond 260 characters.

Run without installing (the service part needs an administrator terminal):

```powershell
dotnet run --project src/WattCost.Service -- --data .\artifacts\dev-data
dotnet run --project src/WattCost.App -p:Platform=x64
```

Compare the raw sensors with HWiNFO, from an administrator terminal:

```powershell
dotnet run --project src/WattCost.Service -- --probe probe.csv 30
```

| Folder | Contents |
|---|---|
| `src/WattCost.Core` | Power model, storage, reports, calibration, view models. No UI code |
| `src/WattCost.Service` | The Windows service: sensors, counting, answering the app |
| `src/WattCost.App` | WinUI 3 app and widget |
| `tests/WattCost.Tests` | Automated tests |
| `installer` | Setup program |

## Reporting a problem

Hardware support is best effort. Please include the device model, the processor and graphics names, the output of the
`--probe` command, and the HWiNFO values from the same moment.

## License

[MIT](LICENSE). Copyright (c) 2026 Mostafa Qaddora. You may use, change and share it, as long as the copyright notice stays.
Third-party components keep their own licenses, listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
