# Portable Utilities App: Architecture & Plan

Dec 6, 2026 · @Mikhail Kochetov

## Summary

Build Rigvet in **C# on .NET 10 with Avalonia 12**: one shared app (UI, data models, reports, safety layer) and a thin backend per OS behind common interfaces. It ships as three separate releases, Windows, macOS and Linux, with the same interface on each.

Windows comes first and gets each tool's data from the same CIM/WMI classes the PowerShell cmdlets use, called directly from C#. macOS and Linux follow as planned milestones. `smartctl` provides drive health on all three.

Ship read-only reports first. Tools that write to disks (benchmark, format, flash, cleanup) wait until the safety layer passes its tests. Three features are weaker than their names suggest: **GPU health**, **cable testing**, and **SMART through USB enclosures**. The plan scopes them honestly below.

Hard rule from day one: the app makes **no network calls on its own**. Traffic comes only from Network tools the user starts (speed test, ping, traceroute, DNS lookup, port check) and an update check that is off by default.

## Tech stack

**Decision: C# on .NET 10 (LTS, supported to November 2028) with Avalonia 12 for the UI, MVVM via CommunityToolkit.Mvvm.**

### Why .NET + Avalonia

- **Same interface everywhere.** Avalonia draws every pixel itself through Skia, so the app looks and behaves the same on Windows, macOS and Linux. Web-view frameworks like Tauri use a different browser engine on each OS, and the Linux one (WebKitGTK) is the usual source of bugs.
- **One language.** UI, logic and native calls are all C#. Contributors need one toolchain, not Rust plus TypeScript.
- **Strong Windows interop.** CIM/WMI, `DeviceIoControl` and SetupAPI are first-class in .NET, which matters because Windows is the first and biggest target.
- **Long-term outlook.** .NET is Microsoft's main platform with a fixed release cycle (a new LTS every two years). [Avalonia 12](https://avaloniaui.net/blog/avalonia-12) shipped April 2026 under MIT, and a [$3M three-year sponsorship from Devolutions](https://avaloniaui.net/blog/year-one-devolutions) grew its team to about 20 people. Tauri is also healthy, so this is a choice of fit, not of survival.

**Costs to accept:** releases are bigger (roughly 30 to 70 MB per OS, to be measured in M0, versus \~10 MB for Tauri), the UI looks consistent but not native to each OS, and Avalonia has fewer ready-made components than the web ecosystem.

### How it fits together

- **`Rigvet.Core`** holds everything shared and has no OS code: data models, interfaces (`IBatteryProbe`, `IDiskProbe`, `IDiskWriter`, ...), the safety layer, cleanup planner, benchmark engine, flash writer, `smartctl` JSON parser, and report export.
- **`Rigvet.App`** is the Avalonia UI. It only talks to Core interfaces, never to an OS directly.
- **`Rigvet.Platform.Windows` / `.MacOS` / `.Linux`** each implement the interfaces for one OS. Each release references only its own platform project, so the Windows build carries no macOS code.
- **JSON schemas** (`schemas/`) define each report. They are the export format, and recorded outputs in `tests/fixtures/` let people send data from odd hardware for bug reports.

### How it gets Windows data (and the PowerShell question)

- Most PowerShell hardware cmdlets are thin wrappers over CIM classes: `Get-PhysicalDisk` reads `MSFT_PhysicalDisk`, `Get-NetTCPConnection` reads `MSFT_NetTCPConnection`. The app queries those classes **in-process through `Microsoft.Management.Infrastructure`**. Same data as the cmdlets, no process spawn, fast and trim-friendly.
- **Hosting PowerShell in-process is not recommended.** The `Microsoft.PowerShell.SDK` package adds tens of MB, has [known problems with single-file publishing](https://github.com/PowerShell/PowerShell/issues/18225), and doesn't support trimming or native AOT.
- The few cmdlets with no CIM equivalent (for example `Delete-DeliveryOptimizationCache`) run out-of-process via `powershell.exe -NoProfile -Command -`, script piped on stdin, never `-EncodedCommand` (antivirus treats that as malware behaviour).
- Low-level calls (`DeviceIoControl`, volume locking, USB hub IOCTLs) use [CsWin32](https://github.com/microsoft/CsWin32), which generates P/Invoke code from Windows metadata.

### Admin and root rights

- The app always runs as a normal user. Anything that needs admin/root goes to a small **elevated helper** with a fixed command list (read SMART, format, flash, clean system folders). The helper checks every argument itself; the UI can't send it arbitrary commands.
- Windows: the same exe relaunched with `--helper` via a UAC prompt, talking over a named pipe. Linux: `pkexec` with a polkit policy. macOS: a privileged helper registered with `SMAppService` (needs signing).

### Packaging, per OS

| OS | Portable | Installer | Signing |
| --- | --- | --- | --- |
| Windows | Single self-contained .exe (`PublishSingleFile`, trimmed) | [Velopack](https://velopack.io) or Inno Setup; winget and Scoop listings later | [SignPath Foundation](https://signpath.org/) (free for OSS) or Azure Trusted Signing. Unsigned = SmartScreen warnings |
| macOS | .app in a .dmg (arm64 and x64 builds) | Same .dmg | Apple Developer account, $99/year, for signing and notarization. Without it, macOS blocks the app for most users |
| Linux | AppImage | .deb and .rpm | Not required. Avoid Flatpak and Snap: their sandboxes block raw disk access |

Updates are opt-in only. If enabled, the app checks GitHub Releases and nothing else.

## UI design

Dark mode by default, light mode one click away, neon violet accent, and the interface in English, German and Russian. Both switches sit in the top-right corner. Everything here is built to keep RAM and CPU low.

### Theme

- Avalonia's built-in **Fluent theme**, no third-party theme packages. The app starts with `RequestedThemeVariant = Dark`; the toggle flips `Application.Current.RequestedThemeVariant` at runtime, no restart.
- Colours live in one file per mode (`Themes/Tokens.Dark.axaml`, `Themes/Tokens.Light.axaml`) as named tokens. Views never use raw hex values, so a palette change is one file.
- **Red is for focus and primary actions only.** Because red is the accent, destructive buttons (Format, Flash, Delete) look different from primary ones: outlined in the danger colour, red text, always with a warning icon, filled only while the pointer is on them.
- **Flat pages, no floating boxes.** Sections have no card background or border box; they are separated by thin horizontal rules only. A rule is as wide as its section (tiles in a row get separate rules with gaps between them) and stops at the page margins; page titles get a short red rule. No vertical separators: the sidebar sits on the window background.
- No glow, blur, acrylic or transparency, which cost GPU and RAM. A 2 px red focus ring, the red title rule and the red active-tab underline carry the look.

Palette (v0.4.0, Rigvet). Text pairs pass WCAG AA against their background; white on the dark-theme accent is 4.2:1 (button labels are semibold).

| Token | Dark (default) | Light | Use |
| --- | --- | --- | --- |
| Background | `#0F0F0F` | `#FFFFFF` | Window, sidebar, top bar |
| Surface | `#171717` | `#F6F6F6` | Flyouts, menus, input fields |
| Surface raised | `#222222` | `#EBEBEB` | Selected list row, menus |
| Border | `#333333` | `#D4D4D4` | Horizontal rules |
| Text | `#FFFFFF` | `#000000` | Body text |
| Text muted | `#A3A3A3` | `#555555` | Labels, captions |
| Accent | `#E5383B` (red, 4.5:1 on background) | `#C8102E` (5.9:1) | Primary buttons, focus ring, active tab, title rule |
| Accent hover | `#F0454B` | `#A50D26` | Hover state |
| Text on accent | `#FFFFFF` | `#FFFFFF` | Label on a red button |
| Danger | `#FF5C70` | `#C62839` | Destructive actions, failing health |
| Warning | `#FFB020` | `#A15C00` | Degraded health |
| Success | `#3DDC97` | `#1C7C4F` | Healthy |

### Top-right switches

```
┌─ Rigvet ─────────────────────────────────── [🇺🇸 EN ▾] [☀] ─┐
│ Dashboard · Battery · CPU · GPU · Storage · Ports · Tools          │
                                              ┌─────────┐
                                              │ 🇺🇸 EN  ✓ │
                                              │ 🇩🇪 DE    │
                                              │ 🇷🇺 RU    │
                                              └─────────┘
```

- **Language:** one compact button showing the current flag and code (`EN`). Click opens a three-item menu: US flag EN, DE flag DE, RU flag RU. Menu items add the language's own name (English, Deutsch, Русский), so a user stuck in the wrong language can still find theirs.
- **Theme:** one 32 px icon button. In dark mode it shows a sun ("switch to light"), in light mode a moon. Tooltip says what the click does.
- **Flags must be drawn, not emoji.** Windows has no flag emoji: it shows the letters "US" instead. Ship the three flags and the sun/moon as small vector paths (`StreamGeometry`) in `Assets/Icons.axaml`. They're a few hundred bytes each and scale crisply.
- Both choices save to `settings.json` (next to the exe in portable mode). First launch: dark theme, and the language follows the OS if it's German or Russian, otherwise English.

### Languages (EN, DE, RU)

- Strings in `Localization/Strings.resx`, `Strings.de.resx`, `Strings.ru.resx`. A small `{l:Tr Key}` markup extension updates every label live when the language changes, no restart.
- Switching also sets `CurrentCulture`, so numbers and dates format correctly: `1.5 GB` in English, `1,5 GB` in German, `1,5 ГБ` in Russian.
- **Russian plurals** have three forms (1 файл, 2 файла, 5 файлов). Use a plural-aware formatter (for example SmartFormat) from the first string, or retrofitting hurts.
- **German and Russian run 20 to 35% longer** than English. Buttons and table headers must allow wrapping or growth; CI renders each page in all three languages to catch clipped text.
- Bundle the Inter font (`Avalonia.Fonts.Inter`), which covers Latin and Cyrillic, so text looks the same on every OS.
- Technical terms (SMART, NVMe, USB, CIM) stay untranslated in all three languages.
- Don't enable `InvariantGlobalization` to save size: it would break German and Russian number formatting.

### Keeping RAM and CPU low

A .NET + Skia app has a floor of roughly 60 to 100 MB of RAM. It can't match a tiny native Win32 tool, but it can stay near that floor.

- **Budget:** under 120 MB RAM and near 0% CPU when idle on the dashboard. Measured in CI from M0; a build that exceeds it fails.
- Create each page the first time it's opened and release it when you leave. Only the visible page polls hardware, and polling stops when the window is minimized.
- No animations except short state transitions; none at all if the OS asks for reduced motion.
- Compiled bindings (default in Avalonia 12), trimming, and workstation GC with concurrent GC off (`<ConcurrentGarbageCollection>false</ConcurrentGarbageCollection>`) for a smaller memory footprint.
- Icons are vector paths, not image files or an icon font. No WebView anywhere.

## Repo structure

One solution: a shared UI and core, plus one thin platform project per OS. Adding a tool means one interface in Core, one implementation per OS, one view.

```
rigvet/                                # github.com/rigvet/rigvet
├─ README.md                          # what it does, "no telemetry" statement, downloads
├─ PRIVACY.md                         # every network call that exists (none in the background)
├─ SECURITY.md                        # reporting issues; what destructive tools do
├─ LICENSE                            # MIT or GPL-3 (see open questions)
├─ THIRD_PARTY.md                     # smartmontools (GPL-2), Avalonia (MIT), ...
├─ Rigvet.sln
├─ Directory.Build.props              # .NET 10, nullable, warnings as errors
├─ schemas/                           # JSON Schema per report, shared by all OSes
│  ├─ battery / cpu / gpu / memory .schema.json
│  ├─ disks / smart / usb-ports / net-ports .schema.json
│  └─ benchmark / cleanup-plan .schema.json
├─ src/
│  ├─ Rigvet.App/                    # Avalonia UI, identical on every OS
│  │  ├─ Views/                       # Dashboard, Battery, Cpu, Gpu, Memory, Storage,
│  │  │                               # Ports, Benchmark, Flash, Format, Cleanup, Settings
│  │  ├─ ViewModels/
│  │  ├─ Controls/                    # DiskPicker, DangerConfirm, ReportCard, TopBar
│  │  ├─ Themes/                      # Tokens.Dark.axaml (default), Tokens.Light.axaml
│  │  ├─ Assets/Icons.axaml           # vector paths: flags US/DE/RU, sun, moon, tool icons
│  │  ├─ Localization/                # Strings.resx, Strings.de.resx, Strings.ru.resx, Tr extension
│  │  └─ Program.cs                   # wires in the platform backend
│  ├─ Rigvet.Core/                   # shared logic, no OS calls
│  │  ├─ Abstractions/                # IBatteryProbe, ICpuProbe, IGpuProbe, IMemoryProbe,
│  │  │                               # IDiskProbe, ISmartProbe, IUsbProbe, INetPortProbe,
│  │  │                               # IDiskWriter, ICleanupTargets, IElevation
│  │  ├─ Models/                      # records matching schemas/
│  │  ├─ Safety/                      # DiskGuard, ConfirmationPolicy, AuditLog
│  │  ├─ Cleanup/                     # Planner (scan) + Executor (approved plan only)
│  │  ├─ Benchmark/                   # cache-bypassing read/write engine
│  │  ├─ Flash/                       # .img/.iso/.zip/.xz reader, SHA-256 verify
│  │  ├─ Smart/                       # smartctl --json runner + parser
│  │  └─ Reports/                     # HTML/JSON export, local files only
│  ├─ Rigvet.Platform.Windows/
│  │  ├─ Cim/                         # Win32_*, root\wmi, MSFT_PhysicalDisk, MSFT_NetTCPConnection
│  │  ├─ Native/                      # CsWin32: DeviceIoControl, NVMe log, USB IOCTLs, volume lock
│  │  ├─ PowerShell/                  # out-of-process runner for the few cmdlet-only tasks
│  │  └─ Elevation/                   # UAC relaunch + named pipe
│  ├─ Rigvet.Platform.MacOS/
│  │  ├─ Commands/                    # system_profiler -json, diskutil -plist, ioreg, pmset, lsof
│  │  ├─ Native/                      # IOKit P/Invoke where commands fall short
│  │  └─ Elevation/                   # SMAppService privileged helper
│  ├─ Rigvet.Platform.Linux/
│  │  ├─ Sysfs/                       # /sys/class/power_supply, hwmon, drm, usb
│  │  ├─ Commands/                    # lsblk -J, lscpu -J, ss, udevadm, mkfs.*
│  │  └─ Elevation/                   # pkexec + polkit policy
│  └─ Rigvet.Helper/                 # elevated helper: fixed command list, validates args
├─ tests/
│  ├─ Rigvet.Core.Tests/
│  ├─ Rigvet.Platform.Windows.Tests/  (and .MacOS / .Linux)
│  ├─ fixtures/                       # recorded outputs from real machines, per OS
│  └─ disk-sandbox/                   # virtual disks: VHDX (Win), hdiutil (Mac), loop (Linux)
├─ vendor/
│  └─ smartmontools/                  # pinned smartctl per OS + hashes
├─ packaging/
│  ├─ windows/                        # Velopack/Inno config, app manifest
│  ├─ macos/                          # Info.plist, entitlements, dmg layout, notarize script
│  └─ linux/                          # AppImage recipe, .deb/.rpm, .desktop, polkit policy
├─ docs/
│  ├─ architecture.md
│  ├─ adding-a-tool.md
│  └─ known-limitations.md
└─ .github/
   ├─ workflows/
   │  ├─ ci.yml                       # matrix: windows, macos, ubuntu; tests + format check
   │  └─ release.yml                  # build, sign, upload 3 releases + SHA256SUMS
   └─ ISSUE_TEMPLATE/hardware-report.yml
```

`tests/disk-sandbox/` is the important one: format and flash are tested against virtual disks on each OS (VHDX on Windows, `hdiutil` images on macOS, loop devices on Linux), never against real drives.

## Tool map

Thirteen tools. Eight are read-only; five write to disk and go behind the safety layer. **Admin** = needs admin on Windows or root on macOS/Linux.

| Tool | Windows | macOS | Linux | Admin | Risk |
| --- | --- | --- | --- | --- | --- |
| Battery report | `powercfg /batteryreport /xml`; CIM `root\wmi`: `BatteryStaticData`, `BatteryFullChargedCapacity`, `BatteryCycleCount` | `system_profiler SPPowerDataType -json`; `ioreg -rn AppleSmartBattery` | `/sys/class/power_supply/BAT*/` (`energy_full`, `energy_full_design`, `cycle_count`) | No | Read-only |
| CPU report | `Win32_Processor`, `Win32_CacheMemory`; perf counter `% Processor Performance` for throttling | `sysctl machdep.cpu` / `hw.*`; `system_profiler SPHardwareDataType` | `lscpu -J`; `/sys/devices/system/cpu/cpufreq`; temps from `/sys/class/hwmon` | No | Read-only |
| GPU report | `Win32_VideoController`; registry `qwMemorySize` for VRAM; perf counters `GPU Engine`; Event Log `Display` 4101; `nvidia-smi` if present | `system_profiler SPDisplaysDataType -json` | `lspci`; `/sys/class/drm/card*/device` (AMD load, temp, VRAM); `nvidia-smi` if present | No | Read-only |
| Memory report | `Win32_PhysicalMemory` | `system_profiler SPMemoryDataType` (Apple Silicon: total only) | `/proc/meminfo`; per-module detail via `dmidecode` | Linux per-module only | Read-only |
| Disk inventory | CIM `MSFT_Disk`, `MSFT_PhysicalDisk`, `MSFT_Partition`, `MSFT_Volume` | `diskutil list -plist`, `diskutil info -plist` | `lsblk -J -O` | No | Read-only |
| Storage health (SMART) | `smartctl --json`; native fallback: `MSFT_StorageReliabilityCounter` + NVMe health log via `IOCTL_STORAGE_QUERY_PROPERTY` | `smartctl --json` (internal drives) | `smartctl --json` | Yes | Read-only |
| USB / physical ports | CIM `Win32_USBHub`, `Win32_PnPEntity`; `IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX_V2` for link speed | `system_profiler SPUSBDataType -json` (includes speed) | `/sys/bus/usb/devices/*/speed`; `lsusb -t` | No | Read-only |
| Network ports | CIM `MSFT_NetTCPConnection`, `MSFT_NetUDPEndpoint` + process list | `lsof -nP -iTCP -iUDP` | `ss -tulpnH` | To see other users' processes | Read-only |
| Disk benchmark + link test | Shared C# engine, unbuffered + write-through I/O (`FILE_FLAG_NO_BUFFERING`) | Same engine, `F_NOCACHE` | Same engine, `O_DIRECT` | No | Writes a temp file; slight flash wear |
| Format | CIM `MSFT_Disk.Clear` / `Initialize`, `MSFT_Partition`, `MSFT_Volume.Format`; own FAT32 code over 32 GB | `diskutil eraseDisk` | `wipefs`, `sfdisk`, `mkfs.vfat` / `mkfs.exfat` / `mkfs.ntfs` | Yes | **High**: erases a disk |
| Flash image to USB | `\\.\PhysicalDriveN` + `FSCTL_LOCK_VOLUME` / `FSCTL_DISMOUNT_VOLUME`; shared C# writer + SHA-256 verify | `diskutil unmountDisk` + write `/dev/rdiskN` | `umount` + write `/dev/sdX` | Yes | **Highest**: wrong target wipes a drive |
| Cache cleanup (computer) | `%TEMP%`, `C:\Windows\Temp`, browser caches, thumbnail cache, Recycle Bin; `Delete-DeliveryOptimizationCache` and `DISM /StartComponentCleanup` via PowerShell/exe | Selected `~/Library/Caches` entries, browser caches, Trash | Selected `~/.cache` entries, browser caches, Trash; `journalctl --vacuum-size`, package caches | System folders only | **Medium**: deletes files |
| Cache cleanup (portable drives) | Shared scanner: `._*`, `.Trashes`, `.Spotlight-V100`, `.fseventsd`, `Thumbs.db`, `$RECYCLE.BIN`, `.Trash-*` | Same | Same | No | **Medium** |

## Hard or unreliable features

### On every OS

- **"GPU health" isn't a measurable thing.** You can report model, VRAM, driver version, current load, and (on Windows) driver crash history from Event 4101. Temps and clocks are easy only on NVIDIA via `nvidia-smi`, and on AMD under Linux. Name the page "GPU report", not "GPU health".
- **Cable speed can't be read directly.** No OS exposes a USB-C cable's e-marker chip or power rating to apps. What the app can do: show each USB device's negotiated link speed (480 Mb/s, 5, 10, 20 Gb/s) and run a throughput test with a fast SSD on the other end. If a 10 Gb/s SSD links at 480 Mb/s, the cable or port is the bottleneck. Call it "link speed test" and say what it can't detect.
- **SMART through USB enclosures.** Most USB-to-SATA and USB-to-NVMe bridges block or mangle SMART commands, and each bridge chip (JMicron, ASMedia, Realtek) needs its own passthrough. `smartctl` already handles many on Windows and Linux. Show "health not available through this adapter" instead of a fake "OK".
- **Benchmarks lie unless caches are bypassed.** The engine must use each OS's cache-bypass flag and a test file larger than the drive's own cache, or results show RAM speed.
- **Windows install media.** Windows ISOs can't be written byte-for-byte to USB, and `install.wim` exceeds FAT32's 4 GB file limit. Keep flashing to `.img` and Linux hybrid ISOs; point users to Rufus or the Media Creation Tool for Windows media.

### Windows

- **CPU and GPU temperatures.** No reliable built-in API; `MSAcpi_ThermalZoneTemperature` is missing or frozen on most machines. Real readings need a kernel driver. WinRing0 is now flagged by Defender as vulnerable, and LibreHardwareMonitor moved to [PawnIO](https://ocbase.com/news/winring-driver-alternative-announcement). Plan: no temps at first, then opt-in temps via LibreHardwareMonitorLib + PawnIO.
- **`MSFT_StorageReliabilityCounter` is often empty** for wear and temperature. Read the NVMe health log directly as a fallback.
- **FAT32 over 32 GB.** Windows refuses to format it. Needs a small custom formatter, or offer exFAT instead.
- **Antivirus and SmartScreen.** Raw disk writes + unsigned exe = false positives. Signing is the fix.

### macOS

- **Temperatures on Apple Silicon** have no public API. `powermetrics` needs root and changes between macOS versions. Leave temps out on Mac.
- **SMART on external drives** generally doesn't work on macOS without a third-party driver. Internal Apple SSDs work with `smartctl`.
- **Distribution cost and friction.** Unsigned, unnotarized apps are blocked for most users, and the privileged helper also needs signing. Budget the $99/year before the macOS milestone.
- **Privacy prompts.** macOS asks the user before an app touches removable volumes. Plan the first-run flow around these prompts.

### Linux

- **Distro spread.** Paths and tools differ (`mkfs.exfat` may not be installed, `smartctl` may be missing). Detect and explain rather than fail. Test on Ubuntu LTS and Fedora at minimum.
- **AppImage needs FUSE 2,** which recent Ubuntu doesn't install by default. Document the one-line fix, and ship a .deb too.
- **Wayland.** Avalonia 12 runs on Wayland desktops through XWayland; native Wayland is still in preview. Fine for now.

## Safety design for destructive tools

One wrong click in Flash or Format wipes someone's backup drive. These rules live in `Utilkit.Core/Safety/` so no UI page or script can skip them.

**Picking the target disk**

1. Hide the system disk and boot disk always (`IsSystem`, `IsBoot`, and the disk holding `%SystemDrive%`; on macOS and Linux, the disk holding the root filesystem). No override.
2. Show only removable media by default (bus type USB, SD, MMC). Internal disks appear only behind an "advanced" toggle with a warning.
3. Show model, serial, size, bus, and current volume labels for every disk, so people recognise their drive.
4. Identify a disk by number **plus** serial **plus** size. Disk numbers change when drives are replugged; re-check all three right before the first write and abort if anything differs.
5. Refuse targets larger than 2 TB unless the advanced toggle is on.

**Confirming**

1. A summary screen: "This will erase SanDisk Ultra 64 GB (serial ...). Volumes E: and F: will be lost."
2. The user types the drive's size or label to confirm, not just clicks OK.
3. A 3-second countdown before the write starts, with Cancel.

**While writing**

- Lock and dismount every volume on the disk first; abort if locking fails (something has files open).
- Flash: verify by reading back and comparing SHA-256. Check the image's own checksum before writing if one is given.
- Run every destructive step inside the elevated helper, which repeats these checks itself. Write an audit log line (time, disk identity, action, result) to a local file. Never sent anywhere.

**Cleanup**

- Two steps: scan builds a plan (paths, sizes, totals), the user reviews it, then the executor deletes only items in that plan.
- Allow-list of paths only. Never follow symlinks or junctions. Skip files in use rather than forcing.
- Send to Recycle Bin or Trash where possible. No registry cleaning, ever. It saves nothing and breaks things.

**Testing destructive code**

- CI and local tests run format and flash against virtual disks (VHDX on Windows, hdiutil images on macOS, loop devices on Linux), never real hardware.
- A `--dry-run` mode logs every step without writing.

## Milestones

M1 is the MVP: a useful, safe, read-only Windows app people can try without risk. Nothing that erases data ships on any OS until that OS passes its own virtual-disk tests. Linux comes before macOS because it's free to ship, its hardware data is plain files, and `smartctl` works best there.

&#91;embedded content: milestones · 7 phases, 2 gates on Windows, one test gate per new OS\]

No dates yet. As a rough guide for one person vibecoding part-time, M0 and M1 take a few weeks each; M3 takes longest because of testing. M4 and M5 are mostly new platform code, since the UI, models, safety layer and reports are already done.

## How to work

Humans own every commit, AI can be credited, branches and commits follow one naming scheme, and every release is built by CI from a signed tag. The rules below are enforced by GitHub settings, not just written down.

### AI and authorship

- Claude or other agents may be credited with a `Co-authored-by:` trailer in the commit message. GitHub then shows them as co-authors.
- **A human is the author and committer of every commit**, and a human reviews every change before it merges. Agents never push to the repo or merge pull requests.
- Commits are signed (SSH or GPG key), so GitHub shows them as Verified. The ruleset below rejects unsigned commits.
- The pull request template has a box: "AI helped write this change". It's a disclosure, not a penalty.

### Branches

- Every release has its own branch, `release/X.Y.Z`, created from `main`. All work happens on short-lived branches created from the release branch and merged into it by pull request. `main` holds only released code: a release branch is merged into it when that version ships.
- Branch names are `type/short-description`, optionally with the issue number: `feat/battery-report`, `fix/42-usb-speed-crash`.

| Prefix | For |
| --- | --- |
| `feat/` | A new feature or tool |
| `fix/` | A bug fix |
| `docs/` | Documentation only |
| `refactor/` | Code change with no behaviour change |
| `perf/` | Performance or memory improvement |
| `test/` | Tests only |
| `ci/` | Workflows and build pipeline |
| `chore/` | Dependencies, tooling, housekeeping |

### Commits and pull requests

- Commit messages follow [Conventional Commits](https://www.conventionalcommits.org/): `feat(battery): show cycle count`, `fix(flash): re-check disk serial before write`. A `!` or `BREAKING CHANGE:` marks a breaking change. This is what lets release notes be generated automatically.
- Pull requests are squash-merged, so each one becomes one clean commit on the release branch with a Conventional Commits title; the release branch then lands on `main` as one `chore(release): vX.Y.Z` commit.
- A **ruleset on `main`** requires: a pull request, passing CI on all three OSes, signed commits, linear history, and no force pushes or deletions.
- `CODEOWNERS` marks `src/Rigvet.Core/Safety/` and the Flash, Format and Cleanup code as needing review from a named maintainer.
- **One catch for a solo maintainer:** GitHub doesn't let you approve your own pull request. If the ruleset requires an approval, you can't merge alone. Either add a second maintainer (a colleague or your uncle) or require approvals only for the safety-critical paths and self-review the rest against the PR checklist.

### Versions and releases

- Versions follow [Semantic Versioning](https://semver.org/): `0.x` until Windows v1.0 (M3), then `MAJOR.MINOR.PATCH`. Pre-releases are tagged like `v0.3.0-beta.1`.

Release steps:

1. On the release branch, a maintainer runs [git-cliff](https://git-cliff.org/) locally to update `CHANGELOG.md` from the Conventional Commits, bumps the version in `Directory.Build.props`, and merges `release/X.Y.Z` into `main` by pull request. (Bot tools like release-please would commit as a bot, which breaks the humans-only rule.)
2. The maintainer creates a signed tag on `main` (`git tag -s vX.Y.Z`) and pushes it.
3. `release.yml` builds all three OSes from that tag, signs the binaries, and attaches build provenance (`actions/attest-build-provenance`), so anyone can verify a download came from this repo with `gh attestation verify`. CI builds files but never commits.
4. CI uploads to a **draft** GitHub Release: `rigvet-X.Y.Z-win-x64-portable.exe`, `rigvet-X.Y.Z-win-x64-setup.exe`, `rigvet-X.Y.Z-linux-x64.AppImage`, `.deb`, `rigvet-X.Y.Z-macos-arm64.dmg`, and `SHA256SUMS`, with the changelog section as release notes.
5. A human checks the notes and assets, then publishes. Beta builds are published as pre-releases.

### Latest release on the main page

- GitHub shows the newest release in the repo's right-hand sidebar automatically, as long as it is published as **Latest** (not a pre-release) and the "Releases" box is ticked in the repo's About settings.
- The README starts with a version badge and a download button that links to `https://github.com/rigvet/rigvet/releases/latest`. That link always points to the newest stable release, so it never needs editing.

### Files this adds to the repo

`CONTRIBUTING.md` (these rules), `CHANGELOG.md`, `.github/CODEOWNERS`, `.github/pull_request_template.md`, and `cliff.toml`.

## Open questions

- **License: MIT or GPL-3?** MIT invites the most reuse. GPL-3 stops someone repackaging it as closed adware, which happens to utilities like this. Bundling `smartctl` (GPL-2) as a separate program works with either.
- **"Port report" means what?** This plan covers both physical USB ports and open network ports. Drop one if that's not what you meant.
- **Name.** Decided: Rigvet ("one tool to rule them all"; renamed from All-in-One Device Kit / aiodk in v0.4.0), repo rigvet/rigvet. Check the short name is free on winget and Homebrew before the first release.
- **Who pays for signing?** SignPath Foundation (Windows) is free but has an application and review. macOS needs the $99/year Apple account before M5.
- **Linux distros to support.** Proposed: current Ubuntu LTS and Fedora. Others best-effort.
