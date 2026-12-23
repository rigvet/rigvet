# Rigvet

[![Latest release](https://img.shields.io/github/v/release/rigvet/rigvet?include_prereleases&label=release)](https://github.com/rigvet/rigvet/releases/latest)
[![CI](https://github.com/rigvet/rigvet/actions/workflows/ci.yml/badge.svg)](https://github.com/rigvet/rigvet/actions/workflows/ci.yml)

**One tool to rule them all.** Vet your PC: battery, CPU, GPU, memory, disks, drive health, USB and network ports, OS details and your internet connection. Write disk images, format drives, clean up and much more, all in one light, portable app.

Rigvet was called **aiodk** (All-in-One Device Kit) up to v0.3.2. Settings, history and the audit log move over automatically on the first start of v0.4.0.

Made by [Michael Kochetov](https://kochetovmike.github.io/) in Austria.

**Website:** [rigvet.github.io](https://rigvet.github.io/)

## Download (v0.4.2, Windows 10/11 x64)

| Package | File | Notes |
| --- | --- | --- |
| **Installer** | [rigvet-0.4.2-win-x64-setup.exe](https://github.com/rigvet/rigvet/releases/download/v0.4.2/rigvet-0.4.2-win-x64-setup.exe) | Installs for the current user (no admin needed) with a Start menu entry and an uninstaller. Settings go to `%APPDATA%\rigvet`. |
| **Portable** | [rigvet-0.4.2-win-x64-portable.exe](https://github.com/rigvet/rigvet/releases/download/v0.4.2/rigvet-0.4.2-win-x64-portable.exe) | One self-contained `.exe`, nothing to install. Run it from anywhere, even a USB stick; settings stay next to it. |

Checksums: [SHA256SUMS](https://github.com/rigvet/rigvet/releases/download/v0.4.2/SHA256SUMS). Every release file is built by GitHub Actions from the tagged source and can be verified with `gh attestation verify <file> --repo rigvet/rigvet`. Builds aren't code-signed yet, so Windows SmartScreen may warn on first run. All releases: [github.com/rigvet/rigvet/releases](https://github.com/rigvet/rigvet/releases).

Each release also contains the **store edition**, `rigvet-X.Y.Z-win-x64-store.msix`, for the Microsoft Store: the same app without the features that need administrator rights (Format, Flash image, system cleanup), updated by the Store. It is unsigned until the Store signs it, so install the store edition from the Store, not from GitHub.

**No Windows PC at hand?** The [Rigvet web app](https://rigvet.github.io/app/) runs in any browser on Windows, macOS, Linux, Android and iOS and installs as an app. It covers what a browser can see (system, battery, GPU, displays, devices, network, a storage benchmark, device tests and a developer toolbox); drive health and the disk tools need this app.

> **Status: v0.4.** Windows only. Read-only reports, network tools and storage tools (benchmark, format, flash, cleanup). macOS and Linux are planned for later milestones.

## No telemetry

Rigvet makes **no network calls on its own** and never uploads anything. Network traffic happens only when you start a Network tool (speed test, ping, traceroute, DNS lookup, port check), and only to the server or host that tool names. Reports are exported only to files you choose. See [PRIVACY.md](PRIVACY.md).

## What's in it

| Page | What it shows |
| --- | --- |
| Device check | A full check for buying or selling a laptop: identity and specs, Windows activation, TPM and Secure Boot, battery wear, drive health and speed, an optional CPU load test, crashes, and hands-on tests (dead pixels, keyboard, speakers, touchpad); a verdict and reason per item; export as JSON/HTML |
| Dashboard | Live CPU load, memory, battery, uptime; summary of every report; export a full system report |
| Battery | Design vs full-charge capacity (wear), cycle count, chemistry, charge state; capacity history and average drain from the Windows battery report |
| CPU | Model, cores/threads, clocks, cache, load and performance vs base clock |
| GPU report | Adapters, VRAM, driver version and date, load, recent driver resets |
| Memory | Total/available, each module's size, speed, type and part number |
| Storage | Disks, partitions and volumes; drive health (SMART) |
| Ports | USB devices with negotiated link speed; open TCP/UDP ports with owning process |
| Temperatures | Thermal zones, drive (SMART/NVMe) and GPU temperatures where Windows exposes them, with normal/warm/hot badges; says plainly what isn't available |
| Displays | Each monitor's name and maker, resolution, refresh rate, size, connection (HDMI, DisplayPort, USB-C, built-in), HDR, scaling |
| Startup & load | Programs that start with Windows and whether they're enabled; heaviest processes by CPU and memory |
| Crash history | Blue screens with plain-language bug check explanations, unexpected shutdowns, app crashes and hangs from the last 30 days |

Network tools, no admin rights needed:

| Tool | What it does |
| --- | --- |
| Speed test | Download, upload, ping and jitter against Cloudflare (`speed.cloudflare.com`), same method as [netspeedtest](https://kochetovmike.github.io/netspeedtest/) |
| Ping, Traceroute | Reachability, round-trip times, and every router on the way |
| DNS lookup | Addresses of a name, or the name of an address |
| Port check | Whether a TCP port on a host accepts connections |
| Adapters | Each network adapter's addresses, link speed, gateway and DNS servers |
| Wi-Fi | Current connection (signal, channel, band, standard, link rate, security), nearby networks and channel congestion; scans only when you press Scan |

Storage tools:

| Tool | What it does |
| --- | --- |
| Benchmark | Sequential and random 4K read/write speed of a volume, with the OS cache bypassed; writes only a temporary test file; results export as JSON or HTML |
| Format | Erases a removable drive and creates one FAT32, exFAT or NTFS partition (MBR or GPT), quick or full (zero-fill); FAT32 also on drives over 32 GB |
| Flash image | Writes `.img`, `.iso`, `.gz` or `.zip` images to a USB drive or SD card and verifies them by reading back (SHA-256) |
| Clean up computer | Temp files, browser caches (never cookies or history), crash dumps, update caches and the Recycle Bin: scan, review, then delete |
| Clean up drives | macOS and Windows leftovers on USB sticks and SD cards (`.Trashes`, `._*`, `Thumbs.db`, ...) |
| Audit log | Every format, flash and cleanup step the helper logged, with filters |

OS tools, read-only:

| Tool | What it shows |
| --- | --- |
| Operating system | Edition, release, build, install date, uptime, activation, antivirus, and whether the release still gets security updates (with the end date) |
| Updates | Installed updates, pending restart and why, paused updates, update policies and the Windows Update service |
| Developer tools | Versions of Git, Node.js, Python, .NET, Java, Docker, VS Code, WSL and more on PATH (read from the files, never run); .NET SDKs, WSL distributions, Visual Studio; Developer Mode, long paths, execution policy; PATH problems; the hosts file |

Format and Flash never list the system disk, show internal and >2 TB disks only behind an Advanced switch, check the drive's serial and size again right before writing, and ask you to type its size before a 3-second countdown. Writing to disks and cleaning system folders run in a separate administrator helper (one UAC prompt per operation) that repeats every check and keeps a local audit log. Start `rigvet.exe --dry-run` to go through every step without writing anything. Driver tools are to be decided. The app opens on a Home page with an overview of everything above.

Long runs (benchmarks, format, flash, cleanup, network tests, Device check) keep running when you switch pages; the **History** button in the top-right corner lists running and finished ones.

Every report can be exported as JSON (validated by the schemas in [`schemas/`](schemas/)) or as a self-contained HTML page.

The UI comes in English, German and Russian. It starts in English with a dark theme; both switch with one click.

### Known limits

- **SMART** needs the app to run as administrator. Drives behind USB adapters often block SMART; Rigvet then says so instead of showing a fake "OK". If `smartctl` ([smartmontools](https://www.smartmontools.org/)) is installed, Rigvet uses it for richer data.
- **Cable speed can't be read by any OS.** Rigvet shows each USB device's negotiated link speed and flags devices that linked slower than they support.
- **No CPU package temperature or fan speed on Windows.** Windows has no built-in API for them without a kernel driver; GPU temperature appears only when the graphics driver reports it.

More in [docs/known-limitations.md](docs/known-limitations.md). Plans are in [docs/roadmap.md](docs/roadmap.md).

## Building from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```sh
dotnet build Rigvet.sln
dotnet test --solution Rigvet.sln
dotnet run --project src/Rigvet.App
```

Portable single-file Windows build, then the installer (needs [Inno Setup 6](https://jrsoftware.org/isinfo.php)):

```sh
dotnet publish src/Rigvet.App -c Release -r win-x64 -o artifacts/win-x64
pwsh packaging/windows/build-installer.ps1 -Version 0.4.2 -SourceDir artifacts/win-x64 -OutputDir artifacts/installer   # -> artifacts/installer/rigvet-0.4.2-win-x64-setup.exe
```

See [docs/architecture.md](docs/architecture.md) and [CONTRIBUTING.md](CONTRIBUTING.md).

### Contributing: release branches

The only requirement for merging is a pull request with passing CI. As a working convention, each release has its own branch, `release/X.Y.Z`, created from `main`; branch your work from it (`feat/…`, `fix/…`, `docs/…`) and open the pull request against it. When the release is ready, the release branch is merged into `main` and tagged, which publishes it as the latest release. Details: [CONTRIBUTING.md](CONTRIBUTING.md#branches).

## License

[MIT](LICENSE) © 2026 Michael Kochetov. Third-party components are listed in [THIRD_PARTY.md](THIRD_PARTY.md).
