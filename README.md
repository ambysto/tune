# Ambysto Tune

Windows hides many useful settings in the registry, Settings pages and Explorer options that people change by hand and forget.
Tune turns them into toggles. It saves the original value before it writes, and puts it back in one click. This repository holds
the Windows app (Windows 11 24H2 or later, x64); the specification of the behaviour is in [`docs/spec/`](docs/spec/) (it was
written for the Mac app first, and each file has its Windows notes).

- **Tweaks as toggles** for Explorer, the taskbar and Start, search and animation preferences, each with a plain explanation.
- **A change journal** that records every change before it is made, with Restore all and detection of changes made outside Tune.
- **Read and guide** views: your startup entries (toggle), a privacy checklist with deep links, and search indexing status.

Tune needs no administrator rights, no UAC prompt and no reboot, and has no tray icon or login item. It makes no tweak that
weakens security (Defender, the firewall, BitLocker, updates).

## Free and Pro

Tune is open source and free to use. Safety is never behind the paywall: every tweak, the journal, Restore all, drift detection,
the restore script and the last 7 days of history are free. Pro adds one-click presets, the report "What changed on this PC" and
history older than 7 days; a licence key unlocks them and you enter it in About. The full table is in
[`docs/spec/06-free-pro.md`](docs/spec/06-free-pro.md). Pro is paid only if you are happy to pay: "We only charge when you are
happy to pay."

Where the Pro code lives:

- Presets (applying a named set of tweaks, and preset files) and the report are implemented in a separate private module that is
  not in this repository. A build from this repository has no presets and no report.
- History older than 7 days is a retention window in this repository, switched on by the licence key check alone. The key is
  verified offline. Like any check in open source code, it can be edited out of your own build; what a licence gets you is the
  signed build, updates and support, and it is paid on trust.
- Reading and writing preset files has no control in the app yet; its code is in the private module.

A signed build with everything comes through the normal download and licence route on https://tune.ambysto.com/ .

## Build

This builds Tune without the Pro module. You need Windows 11 and the .NET 10 SDK, with Visual Studio or the `dotnet` command line.

```sh
dotnet build windows/Ambysto.Tune.slnx -c Release
dotnet test windows/Ambysto.Tune.slnx -c Release --filter "TestCategory!=Console&TestCategory!=Admin&TestCategory!=ProDebug"
```

The Console and Admin test suites need an interactive session and elevation, so the command above leaves them out.

The app depends on two packages of the Ambysto Kit (`Ambysto.Kit.License`, `Ambysto.Kit.Safety`) by exact version, from nuget.org. The Kit source is at https://github.com/ambysto/ambysto-kit .

## Safety rules

- Tune writes a value only after the journal holds the original, and verifies it after writing; a refused, protected or managed
  tweak is reported and never forced.
- Tune never ends a process on its own: after a tweak that needs Explorer to restart, it asks first.
- Everything stays on this PC: the journal and the history, with no telemetry.

## Contributing

Issues and pull requests are welcome. A change to safety behaviour (what Tune may write) must update the specs in `docs/spec/` in
the same pull request. `scripts/windows-choke-points.sh` lists the APIs the code may not use (a tripwire).

## Licence

Apache License 2.0, see [LICENSE](LICENSE) and [NOTICE](NOTICE). For the "Ambysto" name and logo, see [TRADEMARK.md](TRADEMARK.md).
