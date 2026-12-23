# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/), versions follow [Semantic Versioning](https://semver.org/), and entries are generated from [Conventional Commits](https://www.conventionalcommits.org/) with [git-cliff](https://git-cliff.org/).

## [0.4.3] - 2026-12-23

OS tools for Windows itself, and a Rigvet web app for any device.

### Downloads

- Installer: [rigvet-0.4.3-win-x64-setup.exe](https://github.com/rigvet/rigvet/releases/download/v0.4.3/rigvet-0.4.3-win-x64-setup.exe)
- Portable: [rigvet-0.4.3-win-x64-portable.exe](https://github.com/rigvet/rigvet/releases/download/v0.4.3/rigvet-0.4.3-win-x64-portable.exe)
- Microsoft Store package: [rigvet-0.4.3-win-x64-store.msix](https://github.com/rigvet/rigvet/releases/download/v0.4.3/rigvet-0.4.3-win-x64-store.msix)
- Checksums: [SHA256SUMS](https://github.com/rigvet/rigvet/releases/download/v0.4.3/SHA256SUMS)

### Added

- **OS tools** (new sidebar group, read-only, no network calls):
  - **Operating system**: edition, release (for example 24H2), build, architecture, install date, last boot and uptime, computer name and domain, language and time zone, Windows activation, and the antivirus products Windows Security knows. Shows whether the release still gets security updates and until when, from Microsoft's published lifecycle dates (Home/Pro, Enterprise/Education and LTSC differ); Windows 10 22H2 shows its end of support and Extended Security Updates.
  - **Updates**: installed updates (newest first), whether a restart is pending and why, paused updates, deferral and target-release policies, a WSUS server if one is set, and the Windows Update service state. Warns when the newest update is more than 45 days old.
  - **Developer tools**: versions and paths of 23 common tools on PATH (Git, Node.js, Python, .NET, Java, Go, Rust, CMake, Docker, kubectl, Azure CLI, VS Code, WSL, winget, OpenSSH, curl, ...), read from the files without running them; installed .NET SDKs and runtimes, WSL distributions, Visual Studio instances; Developer Mode, long paths, PowerShell execution policy, sudo, virtualization; PATH entries that are missing, duplicated or relative, and the hosts file.
  - Each page has buttons that open the matching Windows Settings page, and exports as JSON (new schemas `os-info`, `updates`, `dev-tools`) and HTML. `--self-test` runs the three new probes.
- **Rigvet web app** at [rigvet.github.io/app](https://rigvet.github.io/app/), linked next to the Microsoft Store download: as much of Rigvet as a browser allows, on Windows, macOS, Linux, Android and iOS. Installs as an app (PWA) from Chrome, Edge or Safari and works offline. Device check, system and browser, battery, CPU benchmark, GPU, memory, storage, ports and devices, displays, speed test, HTTP ping, DNS lookup, storage benchmark, image checksum (SHA-256), OS and web-feature support, a developer toolbox, keyboard/touchpad/screen/speaker/microphone/camera/gamepad tests, and JSON/HTML export. It says plainly what only the desktop app can see. Source in [rigvet/rigvet.github.io](https://github.com/rigvet/rigvet.github.io/tree/main/site/app).
  - In English, German and Russian, with the desktop app's language menu and dark/light toggle at the top. It starts in the browser's language and the system theme and remembers your choice; the exported HTML report uses the current language and theme.

### Removed

- **Website: the old web tools** (Speed test & diagnostics, Browser & device info, and the PDF & formatting tools before them). The web app replaces them; their old addresses forward to the matching web app page.

## [0.4.2] - 2026-12-09

A store edition for the Microsoft Store (no administrator rights), plus release and test fixes.

### Downloads

- Installer: [rigvet-0.4.2-win-x64-setup.exe](https://github.com/rigvet/rigvet/releases/download/v0.4.2/rigvet-0.4.2-win-x64-setup.exe)
- Portable: [rigvet-0.4.2-win-x64-portable.exe](https://github.com/rigvet/rigvet/releases/download/v0.4.2/rigvet-0.4.2-win-x64-portable.exe)
- Microsoft Store package: [rigvet-0.4.2-win-x64-store.msix](https://github.com/rigvet/rigvet/releases/download/v0.4.2/rigvet-0.4.2-win-x64-store.msix)
- Checksums: [SHA256SUMS](https://github.com/rigvet/rigvet/releases/download/v0.4.2/SHA256SUMS)

### Added

- **Store edition.** Every release now also includes `rigvet-X.Y.Z-win-x64-store.msix`, the package for the Microsoft Store. It is the same app without the features that need administrator rights (Format, Flash image, system cleanup items, restart as administrator, audit log) and without its own update check, since the Store updates it. Its Home page says so and links to the full version. The portable exe and the installer are unchanged. ([plan](https://github.com/rigvet/rigvet/blob/main/docs/limited-edition.md), [Store steps](https://github.com/rigvet/rigvet/blob/main/packaging/windows/STORE.md))

### Fixed

- **Releases are full releases again.** v0.4.0 and v0.4.1 were published as pre-releases, so GitHub had no "Latest" release and *Check for updates* found nothing. Publishing a stable version as a pre-release is now undone automatically and the newest one is marked Latest.

### Build

- The disk sandbox tests for Format no longer fail at random: they compare the partition table and boot area instead of the whole first MiB, where Windows writes to the mounted test volume on its own. A real write is still caught, and the failure now says where it happened.

## [0.4.1] - 2026-12-09

Exported HTML reports now look and read like the app: same theme, same language. Plus groundwork for the Microsoft Store.

### Downloads

- Installer: [rigvet-0.4.1-win-x64-setup.exe](https://github.com/rigvet/rigvet/releases/download/v0.4.1/rigvet-0.4.1-win-x64-setup.exe)
- Portable: [rigvet-0.4.1-win-x64-portable.exe](https://github.com/rigvet/rigvet/releases/download/v0.4.1/rigvet-0.4.1-win-x64-portable.exe)
- Checksums: [SHA256SUMS](https://github.com/rigvet/rigvet/releases/download/v0.4.1/SHA256SUMS)

### Fixed

- **HTML reports match the app** ([#2](https://github.com/rigvet/rigvet/issues/2)): exported reports now use the app's current theme (dark or light) instead of the viewer's system setting, and are written in the app's language (English, German or Russian) with its number and date formats and size units (GB, not GiB). Device check reports keep the localized check names and explanations shown in the app.
- **Silent installs no longer start Rigvet** when run with `/NOLAUNCH`, as the Microsoft Store does. In-app updates still restart the app.

### Build

- CI builds the installer and tests a silent install and uninstall on every run, the same check a Microsoft Store submission needs; the release run also reports whether the files are signed and ready for the Store ([STORE.md](https://github.com/rigvet/rigvet/blob/main/packaging/windows/STORE.md)).
- The release run stops early when README or CHANGELOG don't link to the new version, and publishing a release now checks that its download links work and match `SHA256SUMS`.

## [0.4.0] - 2026-12-09

aiodk is now **Rigvet**: one tool to rule them all. Vet your PC, write images, format disks and much more, all in one place. New name, logo, red theme and a flat look without boxes.

### Downloads

- Installer: [rigvet-0.4.0-win-x64-setup.exe](https://github.com/rigvet/rigvet/releases/download/v0.4.0/rigvet-0.4.0-win-x64-setup.exe)
- Portable: [rigvet-0.4.0-win-x64-portable.exe](https://github.com/rigvet/rigvet/releases/download/v0.4.0/rigvet-0.4.0-win-x64-portable.exe)
- Checksums: [SHA256SUMS](https://github.com/rigvet/rigvet/releases/download/v0.4.0/SHA256SUMS)

### Changed

- **New name: Rigvet** (was aiodk, All-in-One Device Kit). The app is now `rigvet.exe`, release files are `rigvet-X.Y.Z-win-x64-setup.exe` / `rigvet-X.Y.Z-win-x64-portable.exe`, the website is [rigvet.github.io](https://rigvet.github.io/) and the repository is [rigvet/rigvet](https://github.com/rigvet/rigvet). Report exports and their schemas say Rigvet.
- **New home:** Rigvet now lives in the [rigvet](https://github.com/rigvet) organization, with the app in [rigvet/rigvet](https://github.com/rigvet/rigvet) and the website in [rigvet/rigvet.github.io](https://github.com/rigvet/rigvet.github.io). This repository starts with a fresh history; the earlier aiodk releases (download links below) stay where they were.
- **New logo:** a white bar (the rig) over a red check mark (vet), in the app, the window and taskbar icon, the installer and the website.
- **Red accent** instead of violet, in dark and light themes, on the website and in exported HTML reports.
- **Flat look:** no more card boxes. Sections are separated by thin horizontal rules that stop at the page margins, page titles get a short red rule, the sidebar and top bar sit on the window background, and plain buttons are outlined instead of filled.
- **Destructive buttons** (Format, Flash, Clean up, Clear) are outlined in red with a warning icon, so they never look like a primary button.
- New tagline in English, German and Russian.

### Upgrading from aiodk

- On the first start, Rigvet copies your settings, history and audit log from the old `aiodk` folders (`%APPDATA%\aiodk`, `%LOCALAPPDATA%\aiodk`) to the new `rigvet` folders. The old folders are left in place; delete them when you like.
- The installer upgrades an installed aiodk in place and removes the old `aiodk.exe` and its shortcuts. Portable users just replace the exe; settings next to it are kept.
- **aiodk 0.3.x can't install this update by itself** (it only trusts downloads from the old repository name). Download v0.4.0 once from the website or the release page; from then on, **Check for updates** works again.

## [0.3.2] - 2026-12-07

Device check: a full check for buying or selling a laptop. Tests and tools keep running when you switch pages, with a History of running and finished runs.

### Downloads

- Installer: [aiodk-0.3.2-win-x64-setup.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.3.2/aiodk-0.3.2-win-x64-setup.exe)
- Portable: [aiodk-0.3.2-win-x64-portable.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.3.2/aiodk-0.3.2-win-x64-portable.exe)
- Checksums: [SHA256SUMS](https://github.com/kochetovmike/aiodk/releases/download/v0.3.2/SHA256SUMS)

### Added

- **Device check** (new tab next to Home): a full check for buying or selling a laptop, with a plain verdict and reason for each item: model, serial number, BIOS/UEFI, Windows edition and activation, TPM, Secure Boot, battery wear, cycles and capacity trend, drive health, wear and data written, memory, displays, Wi-Fi, USB, blue screens, unexpected shutdowns and startup load. Quick takes about 20 s; Thorough about a minute. No admin rights needed.
- **Device check speed and load tests:** a short drive speed test (temporary file, deleted afterwards) and, in Thorough, a 30 s CPU load test that reports throttling ("ran at X % of base clock") and the hottest temperature.
- **Device check by hand:** dead pixels, keyboard, speakers (left/right) and touchpad buttons, each marked Pass/Fail and included in the report. Export as JSON or HTML for sharing, with serial numbers hidden by default.
- SMART reports include data written for NVMe drives.
- **OS tools** section at the bottom of the sidebar, marked "in progress"; its tools arrive in the next release.
- **Tasks keep running across pages:** benchmark, format, flash, cleanup, speed test, ping, traceroute, DNS lookup and port check run as app tasks, so you can open other pages meanwhile and come back to live progress. The sidebar marks busy tools.
- **History** (top-right button, also linked from the Audit log page): running and finished tasks with state, duration and result, including format, flash and cleanup runs from the audit log. Summaries are kept locally in `history.json` (last 100; Clear history).
- Closing aiodk while tasks run asks first and warns when a drive is being written.

### Changed

- Sidebar sections start collapsed when the app opens; the section of the page you open expands.

## [0.3.1] - 2026-12-07

New diagnostics pages (Temperatures, Displays, Startup & load, Crash history, Wi-Fi), battery capacity history, full format, benchmark export and an audit log viewer. Fixes flashing on USB drives that failed with "Incorrect function".

### Downloads

- Installer: [aiodk-0.3.1-win-x64-setup.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.3.1/aiodk-0.3.1-win-x64-setup.exe)
- Portable: [aiodk-0.3.1-win-x64-portable.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.3.1/aiodk-0.3.1-win-x64-portable.exe)
- Checksums: [SHA256SUMS](https://github.com/kochetovmike/aiodk/releases/download/v0.3.1/SHA256SUMS)

### Added

- **Temperatures:** thermal zones, drive (SMART/NVMe) and GPU temperatures where Windows exposes them without a driver, with normal/warm/hot badges. Says plainly when a sensor isn't available, including CPU package temperature and fans. Refreshes every 2 s only while the page is open.
- **Displays:** each monitor's name and maker, resolution, refresh rate, screen size, connection type (HDMI, DisplayPort, USB-C, built-in), HDR state, primary flag and scaling.
- **Startup & load:** programs that start with Windows (registry Run/RunOnce keys and Startup folders) with their enabled state and publisher, read-only, with a shortcut to Task Manager's Startup apps; a snapshot of the heaviest processes by CPU and memory, without admin rights.
- **Crash history:** blue screens with plain-language explanations of common bug check codes, unexpected shutdowns, and app crashes and hangs from the last 30 days, grouped with counts and last occurrence. Events from the same restart are counted once.
- **Wi-Fi:** current connection (SSID, BSSID, signal, channel, band, Wi-Fi standard, link rates, security), nearby networks from the adapter's cached list, and channel congestion with a recommendation. Scans only when you press Scan; nothing is sent to the internet.
- **Battery:** capacity history (full-charge vs design capacity per period) and average drain on battery, from the Windows battery report; no admin needed.
- **Full format:** Format offers Quick (default) or Full, which overwrites the whole drive with zeros first, with progress, speed, time left and an up-front estimate.
- **Retries for flaky USB drives:** brief errors while erasing, writing or verifying are retried up to 4 times and logged; a lasting failure explains what happened and suggests another port or cable instead of showing a raw error.
- **Benchmark export:** results save as JSON (schema `benchmark.schema.json`) or a self-contained HTML page.
- **Audit log page** (Storage tools): every step the helper logged, with filters, Open folder and Clear.
- `--self-test` also runs the new probes.
- Release builds can be code-signed (Azure Trusted Signing) once signing is configured; see `packaging/windows/SIGNING.md`.

### Changed

- Flash image verifies by reading the drive back with the Windows cache bypassed, so the check sees what is really on the drive.
- Leftover update downloads in the temp folder are deleted on the next start.
- UI text uses short spaced hyphens instead of long dashes.

### Fixed

- Flashing some USB drives failed with "IOException: Incorrect function". Raw writes now use the drive's real length, write the partition table last and tolerate drives that don't support cache flushing.
- The read-back verify could not open the drive (wrong device path).
- Clean up computer said caches go to the Recycle Bin; they are deleted permanently, and the Recycle Bin is only emptied when ticked.

## [0.3.0] - 2026-12-06

Storage tools: Benchmark, Format, Flash image and Clean up, behind a safety layer and an elevated helper. Check for updates on the Home page.

### Downloads

- Installer: [aiodk-0.3.0-win-x64-setup.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.3.0/aiodk-0.3.0-win-x64-setup.exe)
- Portable: [aiodk-0.3.0-win-x64-portable.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.3.0/aiodk-0.3.0-win-x64-portable.exe)
- Checksums: [SHA256SUMS](https://github.com/kochetovmike/aiodk/releases/download/v0.3.0/SHA256SUMS)

### Added

- **Benchmark:** sequential and random 4K read/write speed (SEQ1M Q8T1/Q1T1, RND4K Q32T1/Q1T1) in MB/s, with IOPS for the 4K tests, on any lettered volume. Bypasses the Windows cache and uses incompressible data. Test size 64 MiB-4 GiB, 1-5 passes, best pass reported. The test file sits in a hidden `aiodk-bench` folder and is always deleted. No administrator rights needed.
- **Format:** erases a removable drive and creates one FAT32, exFAT or NTFS partition with MBR or GPT (quick format). FAT32 on drives over 32 GB, which Windows refuses, is written by aiodk itself and checked against Microsoft's FAT specification.
- **Flash image:** writes `.img`, `.iso`, `.raw`, `.bin` and `.dd` images, also inside `.gz` or single-image `.zip` files, byte for byte to a USB drive or SD card, then reads the drive back and compares SHA-256. Warns about ISOs that won't boot from USB when written raw. Refuses images larger than the drive or stored on it. Optional check against a published SHA-256.
- **Clean up computer:** temp files, browser caches (never cookies, history or passwords), thumbnail cache, error reports, crash dumps, Windows Update download cache, DirectX shader cache and, optionally, the Recycle Bin. Scan, review the plan, then confirm. Cache files are deleted permanently, like Windows Disk Cleanup.
- **Clean up drives:** removes macOS leftovers (`._*`, `.DS_Store`, `.Trashes`, `.Spotlight-V100`, …), `Thumbs.db` and `$RECYCLE.BIN` contents, and optionally empty folders, on removable drives only.
- **Safety layer:** the system disk is never listed; internal and >2 TB disks only behind an Advanced switch; the target is checked by number, serial and size before the confirmation, after it, and again in the helper right before the first write; you type the drive size (or label) and get a 3-second cancellable countdown; volumes are locked and dismounted first. Cleanup only touches allow-listed folders, never follows links, skips files in use or changed since the scan, and never touches the registry.
- **Elevated helper:** formatting, flashing and cleaning system folders run in `aiodk.exe --helper`, started through one UAC prompt per operation. It accepts only a fixed command list over a local pipe that only your account can open, repeats every check, and writes a local audit log (`%LOCALAPPDATA%\aiodk\audit.log`).
- **Dry run:** `aiodk.exe --dry-run` goes through every check and logs every step without writing or deleting anything.
- **Check for updates** (Home page): one request to GitHub, only when you press the button. Portable copies show the latest version and link to the website. Installed copies can update in-app after a second confirmation: aiodk downloads the installer and `SHA256SUMS`, verifies size and SHA-256, runs the installer silently and starts again afterwards.

### Changed

- The window opens wider (1320 × 800), and the sidebar has the same width in every language.
- The installer starts aiodk again after a silent per-user install (used by the in-app update).
- `--self-test` also starts an unelevated helper and pings it over the pipe.
- CI runs the storage tests against throwaway VHDX disks (`tests/disk-sandbox/`) on release branches and pull requests.

## [0.2.8] - 2026-12-06

AIODK web tools on the website, and Claude Code skills for releases.

### Downloads

- Installer: [aiodk-0.2.8-win-x64-setup.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.8/aiodk-0.2.8-win-x64-setup.exe)
- Portable: [aiodk-0.2.8-win-x64-portable.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.8/aiodk-0.2.8-win-x64-portable.exe)
- Checksums: [SHA256SUMS](https://github.com/kochetovmike/aiodk/releases/download/v0.2.8/SHA256SUMS)

### Features

- **Website: AIODK web tools**, an expandable sidebar section and a section on the home page, with two pages in the aiodk look:
  - **Speed test & diagnostics**: download, upload, ping and jitter against Cloudflare (same method as the app), your public IP, network and approximate location from Cloudflare's reply, DNS lookup over HTTPS (A, AAAA, CNAME, MX, TXT, NS, SOA, CAA, reverse PTR), and copy-ready network commands for Windows, macOS and Linux. Nothing is sent until you press a button; no geolocation services.
  - **PDF & formatting**: merge and split PDFs (ZIP download), JSON/YAML/TOML and CSV/JSON/Markdown-table conversion, Markdown to HTML with a sandboxed preview, Base64 (text and files, URL-safe option), URL encoding, HTML/XML/regex/SQL/JSON escaping, Unix timestamps, random keys without modulo bias, lorem ipsum and QR codes. Everything runs in the browser; libraries are served from the site, not a CDN.

### Documentation

- **Release skills:** `/release` now covers the whole flow with commands that work on this setup (unsigned commits and annotated tags when no signing key is configured, PR links instead of the GitHub CLI), `/ship` tags `main` after the release PR is merged and recovers from a wrong tag, and `/release-status` shows where a release stands.
- **PRIVACY.md:** what the website's web tools contact, and when.

## [0.2.7] - 2026-12-06

Home page, network tools and a network speed test.

### Downloads

- Installer: [aiodk-0.2.7-win-x64-setup.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.7/aiodk-0.2.7-win-x64-setup.exe)
- Portable: [aiodk-0.2.7-win-x64-portable.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.7/aiodk-0.2.7-win-x64-portable.exe)
- Checksums: [SHA256SUMS](https://github.com/kochetovmike/aiodk/releases/download/v0.2.7/SHA256SUMS)

### Features

- **Home:** a new start page above the sidebar sections. It describes aiodk, shows the feature tree (each tool opens from it) and an About section with links to the website, the author's site, the source and the privacy notes.
- **First launch:** always dark theme and English, whatever the OS language. Both can be changed in Settings as before.
- **Network tools:** Speed test (download, upload, ping and jitter against speed.cloudflare.com, the same method as netspeedtest), Ping, Traceroute, DNS lookup, Port check and Adapters (addresses, gateways, DNS servers and link speed). None of them need admin rights. They send traffic only when you press Start.
- **Self-test:** offline network checks (adapters, loopback ping and port check, `localhost` lookup, HTTP client) so trimming bugs in the network code show up in CI.
- **Website:** a short bullet list of what aiodk does, an About section and a link to the author's site.

### Documentation

- **Privacy:** the rule is now "no network calls on its own". PRIVACY.md lists every call each network tool makes.

## [0.2.6] - 2026-12-06

Tool sections for storage, network and drivers, a website that matches the app, and a release-branch workflow.

### Downloads

- Installer: [aiodk-0.2.6-win-x64-setup.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.6/aiodk-0.2.6-win-x64-setup.exe)
- Portable: [aiodk-0.2.6-win-x64-portable.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.6/aiodk-0.2.6-win-x64-portable.exe)
- Checksums: [SHA256SUMS](https://github.com/kochetovmike/aiodk/releases/download/v0.2.6/SHA256SUMS)

### Features

- **Sidebar:** the Tools section is now **Storage tools** (Benchmark, Format, Flash image, Clean up computer, Clean up drives). New sections: **Network tools**, marked "in progress" (Adapters & Wi-Fi, Connection test), and **Driver tools**, marked "TBD" (Driver search & updates). All tool pages use the same layout and are informational for now.
- **Website:** the same plain look as the app: neutral greys, violet as the only accent, 2 px corners, tighter spacing, and a sidebar caption like the app's section headers. The feature tree shows Diagnostics plus the three tool sections with their status.

### Documentation

- **Release branches:** each release gets a `release/X.Y.Z` branch from `main`, work branches from it, and the release branch is merged into `main` when it ships. This is guidance in CONTRIBUTING.md, README and CLAUDE.md; the only hard requirement for merging is passing CI. Claude Code skills `/work-branch` and `/release` in `.claude/skills/` follow it.

## [0.2.5] - 2026-12-06

Diagnostics and Tools sections in the sidebar, and a plainer look.

### Downloads

- Installer: [aiodk-0.2.5-win-x64-setup.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.5/aiodk-0.2.5-win-x64-setup.exe)
- Portable: [aiodk-0.2.5-win-x64-portable.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.5/aiodk-0.2.5-win-x64-portable.exe)
- Checksums: [SHA256SUMS](https://github.com/kochetovmike/aiodk/releases/download/v0.2.5/SHA256SUMS)

### Features

- **Sidebar sections:** the sidebar now has two collapsible sections. **Diagnostics** holds the read-only pages (Dashboard, Battery, CPU, GPU, Memory, Storage, Ports). **Tools** has one page per planned tool: Benchmark, Format, Flash image, Clean up computer and Clean up drives. Every tool page uses the same layout (what it does, status, risk, admin rights, what it works on, safety rules). The tools are not available yet; they ship after the safety layer passes its tests.
- **Plainer look:** neutral dark greys with white text (white with black text in light mode); violet stays the only accent. Corners are 2 px instead of 6-10 px, and spacing is tighter.

### Fixes

- Dashboard usage bars no longer overflow narrow tiles.

## [0.2.4] - 2026-12-06

App icon and a calmer website.

### Downloads

- Installer: [aiodk-0.2.4-win-x64-setup.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.4/aiodk-0.2.4-win-x64-setup.exe)
- Portable: [aiodk-0.2.4-win-x64-portable.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.4/aiodk-0.2.4-win-x64-portable.exe)
- Checksums: [SHA256SUMS](https://github.com/kochetovmike/aiodk/releases/download/v0.2.4/SHA256SUMS)

### Features

- **App icon:** the aiodk mark from the website is now the icon of the exe, the app window and taskbar, the installer, and the Programs list entry. `packaging/icon/make_icon.py` regenerates it.
- **App navigation:** pages are now in a vertical sidebar on the left (with the app icon and name); the language and theme switches sit in a slim header above the page.
- **Website:** a matching vertical side navigation (a top bar on phones). The page is simpler and less busy. No app mock-up or limits section; the download widget (installer and portable, refreshed from each release) is the centre of the page, and checksums sit behind "Verify your download".

## [0.2.3] - 2026-12-06

Fixes the published app showing "Couldn't read this data" on almost every page.

### Downloads

- Installer: [aiodk-0.2.3-win-x64-setup.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.3/aiodk-0.2.3-win-x64-setup.exe)
- Portable: [aiodk-0.2.3-win-x64-portable.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.3/aiodk-0.2.3-win-x64-portable.exe)
- Checksums: [SHA256SUMS](https://github.com/kochetovmike/aiodk/releases/download/v0.2.3/SHA256SUMS)

### Bug fixes

- **All Windows reports failed in the published exe** (portable and installed, with or without admin): trimming silently dropped the CIM/WMI library (`Microsoft.Management.Infrastructure`), because its DLLs have lowercase file names. Those two assemblies are now kept untrimmed. Debug builds were never affected, which is why tests missed it.

### Tests

- New `aiodk.exe --self-test <file>` mode runs every probe without opening a window. CI and the release workflow now run it against the published exe and fail if any probe errors.

## [0.2.2] - 2026-12-06

Website generated from the latest release. The app is unchanged from 0.2.0.

### Downloads

- Installer: [aiodk-0.2.2-win-x64-setup.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.2/aiodk-0.2.2-win-x64-setup.exe)
- Portable: [aiodk-0.2.2-win-x64-portable.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.2/aiodk-0.2.2-win-x64-portable.exe)
- Checksums: [SHA256SUMS](https://github.com/kochetovmike/aiodk/releases/download/v0.2.2/SHA256SUMS)

### Features

- **Website:** generated from the latest published release at deploy time. The version, release date, download links, file sizes and SHA-256 hashes are baked into the page, so it makes no API calls in the visitor's browser. The site always deploys; with no published release it shows a "no release yet" page.
- **Pages workflow:** runs on release changes, on `site/` changes, daily, and manually (optionally for a specific tag). Release events re-run it on `main`, so deploys never need a tag rule on the `github-pages` environment.

## [0.2.1] - 2026-12-06

Release pipeline fixes. The app itself is unchanged from 0.2.0.

### Downloads

- Installer: [aiodk-0.2.1-win-x64-setup.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.1/aiodk-0.2.1-win-x64-setup.exe)
- Portable: [aiodk-0.2.1-win-x64-portable.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.1/aiodk-0.2.1-win-x64-portable.exe)
- Checksums: [SHA256SUMS](https://github.com/kochetovmike/aiodk/releases/download/v0.2.1/SHA256SUMS)

### Bug fixes

- **CI and release:** check out the repository with plain git, because `actions/checkout` can't fetch SHA-256 repositories.
- **Release:** `SHA256SUMS` no longer tries to hash itself while being written.
- **Release:** the run summary now links the draft release and reminds you to publish it. Download links stay 404 until then. This is why the v0.2.0 files weren't public.

### Features

- **Website:** `site/` is deployed to GitHub Pages (https://kochetovmike.github.io/aiodk/) from the latest published release, automatically when a release is published.

## [0.2.0] - 2026-12-06

Windows packages: an installer and a portable exe.

### Downloads

- Installer: [aiodk-0.2.0-win-x64-setup.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.0/aiodk-0.2.0-win-x64-setup.exe)
- Portable: [aiodk-0.2.0-win-x64-portable.exe](https://github.com/kochetovmike/aiodk/releases/download/v0.2.0/aiodk-0.2.0-win-x64-portable.exe)
- Checksums: [SHA256SUMS](https://github.com/kochetovmike/aiodk/releases/download/v0.2.0/SHA256SUMS)

### Features

- **Windows installer** (Inno Setup): shows the MIT license, installs per user without admin rights (an all-users install is offered), adds a Start menu entry and optional desktop shortcut, and uninstalls cleanly. English, German and Russian setup wizard.
- Installed copies keep settings in `%APPDATA%\aiodk`; the portable exe keeps them next to itself.
- The release workflow builds the installer next to the portable exe and includes both in `SHA256SUMS` and the build attestation.

### Changed

- Publisher and copyright are now Michael Kochetov.
- Software rendering keeps memory use around 100 MB (the GPU renderer used about 180 MB).

## [0.1.0] - 2026-12-06

First draft: a read-only Windows app.

### Features

- Dashboard with live CPU, memory, battery and uptime, plus a summary of every report.
- Battery, CPU, GPU, memory, disk inventory, drive health (SMART), USB port and network port reports.
- Export of each report, or a full system report, as JSON or self-contained HTML.
- JSON Schemas for every report in `schemas/`.
- Dark and light themes; English, German and Russian UI with live switching.
- Portable mode: settings stored next to the executable.
