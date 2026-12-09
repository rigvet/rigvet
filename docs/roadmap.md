# Roadmap

Plans, not promises: order and scope change as work goes on. Every item keeps the app's rules: no network calls you didn't start, honest wording about what the hardware can report, and a person confirming anything destructive. Shipped work is listed in [CHANGELOG.md](../CHANGELOG.md).

## Highest priority: background tasks and history

- **Tasks keep running when you switch tabs.** Today a page is released when you leave it, so a benchmark, format, flash, cleanup, speed test or other long run is tied to its tab. Long runs move into app-level tasks that own their progress, log and cancellation: you can open other tabs while a task runs, and coming back to its tab shows the live progress again. Closing the app with a task running asks first. Destructive tasks keep every safety step (typed confirmation, countdown, helper re-checks); only where the progress is shown changes. Idle pages still poll nothing, so the RAM and CPU budget holds.
- **History.** One list of the latest tasks, both running and finished, with status, duration and result, opening each task's live or final view. Finished format, flash and cleanup runs come from the audit log, which stays the record for destructive steps.
  - Reachable from the **Audit log** page and from a **History** button in the top-right corner, left of the language selector.
  - Kept on this computer only, like the audit log.

## Coming weeks: distribution

- **winget.** A manifest for the Inno Setup installer from each GitHub release (silent install switches, SHA-256 from `SHA256SUMS`), submitted to `microsoft/winget-pkgs`, so `winget install rigvet` works. Later releases can open the manifest update from `release.yml` (for example with `wingetcreate`).
- **Microsoft Store.** List Rigvet as a Win32 app using the same installer (or an MSIX package if that fits better). Store-installed copies would update through the Store, so the in-app updater would point there instead of downloading the installer.
- Possibly **Scoop** for the portable exe, since its manifest is a small JSON file.

## Potential: signed publisher identity

- Sign `rigvet.exe` and the installer with an Authenticode certificate tied to a verified publisher identity: Azure Trusted Signing (the release workflow already has the signing steps, switched off until an account is set up; see [packaging/windows/SIGNING.md](../packaging/windows/SIGNING.md)) or a free open-source programme such as SignPath Foundation.
- Benefits: no SmartScreen "unknown publisher" warning, a smoother Store submission, and the in-app updater can check the signature in addition to SHA-256.
- Depends on identity validation and running cost, so it is not scheduled yet.

## More benchmarks

The Storage Benchmark extended to the rest of the hardware. Read-only, so no elevated helper.

- **CPU:** single- and multi-thread scores (integer, floating point, SIMD, compression, hashing), and a sustained-load mode that watches clocks, temperatures and throttling.
- **RAM:** read, write and copy bandwidth and latency, next to the module speed and channel setup from the Memory page.
- **GPU:** compute throughput and memory bandwidth, possibly a short render test, without breaking the 120 MB RAM budget.
- **Disk:** a mixed read/write profile and a sustained-write test that finds where an SSD's fast cache runs out.
- **USB link check:** measured speed against the negotiated link speed from the Ports page.
- Results export like other reports, with optional comparison against earlier runs kept on this computer. "Benchmark" means a measurement, not a health verdict.

## RAM test

- A memory test that writes and checks patterns (walking ones, moving inversions, random data) across as much free RAM as Windows lets the app lock, with errors reported by address range.
- Honest about its limits: from inside Windows it can't test memory that Windows or other apps are using, so a clean result is "no errors in the tested part". For a full test the page points to Windows Memory Diagnostic (`mdsched.exe`), which runs before Windows starts.
- Runs as a background task (see above) and can be cancelled at any time.

## MCP server for local AI assistants

Let a local assistant (Claude Desktop, Claude Code or any MCP client) ask Rigvet for live stats and reports.

- `rigvet.exe --mcp` over stdio: the client starts Rigvet as a subprocess, no network port is opened.
- Read-only tools first: live stats and every report, plus export in the existing JSON schemas.
- Later, carefully: user-approved network tools and benchmarks. **Never** format, flash or cleanup: those need a person in the app with typed confirmation.
- Rate-limited so an assistant can't keep the CPU busy.

## Storage tools, next steps

- **Fake-capacity USB check:** write and verify the whole drive to catch counterfeit sticks that report more space than they have.
- **Secure erase:** NVMe/ATA sanitize where the drive supports it, behind the same safety layer.
- **Backup image:** read a USB drive or SD card into `.img` / `.img.gz`, verified by SHA-256.
- **Windows installer USB:** make Windows install ISOs bootable from USB (splitting `install.wim` for FAT32). Today Flash only warns about these ISOs.

## Reports and sharing

- **Support bundle:** one HTML/JSON file of every report for a technician, with an option to hide serial numbers.
- **Compare two reports:** before and after an upgrade, or two machines.
- **Command-line reports:** `rigvet.exe --report out.json` without the UI, for scripts and IT admins.

## Platforms

- **Linux backend** (`/sys`, `/proc`, `smartctl`, udisks; loop devices for the disk tests), then **macOS**.
- **Windows on ARM64** build for Snapdragon laptops.

## Interface

- **Mini mode:** a small always-on-top window with live CPU, memory and battery.
- **More languages** beyond English, German and Russian.
- **Keyboard and screen-reader pass** across every page.
