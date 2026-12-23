# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project status

Rigvet ("one tool to rule them all"; called aiodk / All-in-One Device Kit up to v0.3.2) is a portable device-utility app for Windows: battery/CPU/GPU/memory reports, disk inventory, SMART health, USB and network ports, JSON/HTML report export, network tools, (since v0.3.0) the storage tools Benchmark, Format, Flash image and Clean up, behind the safety layer and the elevated helper, and (since v0.4.3) the read-only OS tools Operating system, Updates and Developer tools (`Core/OsTools/`, `Platform.Windows/OsTools/`). The macOS/Linux backends are later milestones. The design source of truth is `Portable Utilities App Architecture & Plan (1).md`.

## Commands

Requires the .NET 10 SDK. `global.json` selects the **Microsoft.Testing.Platform** test runner (xunit v3), so `dotnet test` uses `--solution`/`--project` syntax; classic VSTest-style `dotnet test Rigvet.sln` fails.

```sh
dotnet build Rigvet.sln                                   # TreatWarningsAsErrors is on: keep 0 warnings
dotnet test --solution Rigvet.sln                         # all tests
dotnet test --project tests/Rigvet.Core.Tests/Rigvet.Core.Tests.csproj
dotnet test --project tests/Rigvet.Core.Tests/Rigvet.Core.Tests.csproj --filter-method "*SmartctlJsonParserTests*"   # single test/class
RIGVET_DISK_SANDBOX=1 dotnet test --project tests/Rigvet.Platform.Windows.Tests/Rigvet.Platform.Windows.Tests.csproj --filter-namespace "Rigvet.Platform.Windows.Tests.Sandbox"   # VHDX format/flash tests; elevated shell only
dotnet format Rigvet.sln --verify-no-changes              # CI format check (LF line endings per .editorconfig)
dotnet run --project src/Rigvet.App                       # run the app
dotnet build src/Rigvet.App -p:RigvetNoPlatform=true       # UI only, with UnsupportedPlatformBackend
dotnet publish src/Rigvet.App -c Release -r win-x64 -o artifacts/win-x64   # single-file, self-contained, trimmed rigvet.exe
pwsh packaging/windows/build-installer.ps1 -Version 0.4.2 -SourceDir artifacts/win-x64 -OutputDir artifacts/installer   # Inno Setup 6 installer (run after publish)
pwsh packaging/windows/test-silent-install.ps1 -Installer artifacts/installer/rigvet-0.4.2-win-x64-setup.exe -Version 0.4.2   # silent install/uninstall check; refuses to run where Rigvet is installed
dotnet publish src/Rigvet.App -c Release -r win-x64 -p:RigvetEdition=Limited -o artifacts/win-x64-limited   # store edition (no admin features)
pwsh packaging/windows/build-msix.ps1 -Version 0.4.2 -SourceDir artifacts/win-x64-limited -OutputDir artifacts/msix   # unsigned store MSIX
powershell -File packaging/windows/test-msix.ps1 -Msix artifacts/msix/rigvet-0.4.2-win-x64-store.msix   # installs, self-tests, removes; elevated, Windows PowerShell, CI
```

- Release files are GitHub Release assets built by `release.yml` from a `vX.Y.Z` tag (`rigvet-X.Y.Z-win-x64-portable.exe`, `rigvet-X.Y.Z-win-x64-setup.exe`, `rigvet-X.Y.Z-win-x64-store.msix`, `SHA256SUMS`); binaries are never committed. The tag must match `<Version>` in `Directory.Build.props`. README and CHANGELOG link to the versioned download URLs, so update them on each release (the website updates itself); `release.yml` fails early if they don't. Release flow: see Git workflow.
- CI (`ci.yml`) and `release.yml` share `packaging/windows/build-installer.ps1` and `test-silent-install.ps1`. `/NOLAUNCH` keeps a silent install from starting the app; never change that rule. Never replace assets of a published release.
- **Store edition:** the Microsoft Store gets an unsigned MSIX of the **limited** build (`-p:RigvetEdition=Limited`, or `--limited` at run time for testing), which never asks for administrator rights; Partner Center signs it. `AppEdition` + `LimitedPlatformBackend` in Core take elevation and the helper away (the same switch is meant for later macOS/Linux store builds); `Services/EditionFeatures` hides Format, Flash, Audit log, admin cleanup items, restart-as-admin and the update check, and Home shows a note pointing to the full version. `--self-test` prints `edition: …`. Plan: `docs/limited-edition.md`; Store steps and the `RIGVET_STORE_*` repository variables: `packaging/windows/STORE.md`. New admin-only features must be gated by edition too.
- **Website:** https://rigvet.github.io/ lives in its own repository, [rigvet/rigvet.github.io](https://github.com/rigvet/rigvet.github.io) (template, `build.py`, styles, favicon, and the installable **web app** (PWA) at `site/app/`, which mirrors as much of the desktop app as a browser allows, in EN/DE/RU with the same language and theme toggles; the old `web/` tools only redirect to it). It builds the page from the latest **published** release of this repo (version, links, sizes, SHA-256) and deploys to GitHub Pages: daily, on changes there, and right after a release here changes, via `.github/workflows/site.yml` (needs the `SITE_DISPATCH_TOKEN` secret), which also downloads the published files and checks them against `SHA256SUMS`. Nothing in this repo has to change for a release to appear on the site.
- App icon: `src/Rigvet.App/Assets/rigvet.ico` (exe, window and installer) is generated from the same geometry as `site/favicon.svg` in the website repo by `packaging/icon/make_icon.py` (Pillow); the sidebar logo is the `Logo` drawing in `Assets/Icons.axaml`. Change all three together.
- Legacy name: `LegacyDataMigration` copies `%APPDATA%\aiodk` / `%LOCALAPPDATA%\aiodk` to the `rigvet` folders on first start, `UpdateLeftovers` also sweeps `aiodk-update-*`, and the installer's `[InstallDelete]` removes the old `aiodk.exe` and shortcuts. Keep these until 0.3.x is long gone; elsewhere, `aiodk` should not appear outside old CHANGELOG sections.
- The installer drops `installed.txt` next to the exe, which makes the app keep settings in `%APPDATA%\rigvet` (see `SettingsStore`). Never change the installer's `AppId` GUID; Windows uses it for upgrades and uninstall.

- Package versions are central in `Directory.Packages.props`; `nuget.config` pins nuget.org as the only source.
- `Directory.Build.props` holds `<Version>` (bumped at release), .NET 10, nullable, warnings as errors, and workstation non-concurrent GC. Don't enable `InvariantGlobalization`: it breaks DE/RU number formatting.
- **Always test the published exe, not just Debug:** `rigvet.exe --self-test out.txt` runs every probe headless and exits 1 on any Error (CI and release run it). Trimming once dropped `Microsoft.Management.Infrastructure` (lowercase DLL names confuse ILLink), breaking every CIM probe only in the published exe; the `KeepCimAssembliesUntrimmed` target in `Rigvet.App.csproj` prevents that.
- The app uses software rendering (`Win32RenderingMode.Software` in `Program.cs`). The GPU renderer pushed the working set to ~180 MB vs ~100 MB, over the 120 MB budget.

## Architecture

One solution, a shared core and UI, and a thin backend per OS behind common interfaces.

- **`src/Rigvet.Core`**: all shared logic, **no OS calls**, trim/AOT-compatible. `Abstractions/`: every read-only tool is an `IProbe<TReport>` returning `ProbeResult<T>`. Probes don't throw for expected conditions; they return `Unavailable` / `NeedsElevation` / `Unsupported` / `Error`, and the UI renders a card per status. `IPlatformBackend` bundles the probes; `UnsupportedPlatformBackend` covers OSes without an implementation. `Models/`: records that must stay in sync with `schemas/*.schema.json` (a test validates exporter output against the schemas). `Smart/`: smartctl runner and `--json` parser. `Reports/`: JSON via the source-generated `Serialization/RigvetJsonContext` (register new envelope types there) and self-contained HTML. `Network/`: speed test, ping, traceroute, DNS, port check and adapter list, BCL only (`Ping`, `Dns`, `Socket`, `HttpClient`, `NetworkInterface`), no admin rights, so they need no per-OS backend. `Safety/`: target policy, identity re-check, typed confirmation, audit log. `Helper/`: the helper's NDJSON pipe protocol (`HelperHost` with a fixed command list, `HelperClient`). `Benchmark/`, `Format/`, `Flash/`, `Cleanup/`: each tool's pure logic and helper payloads (own source-generated JSON context); OS access goes through `IBenchmarkIo` / `ICleanupPlatform` / `IHelperLauncher` on the backend.
- **Tests:** xunit v3. Core tests use fixtures in `tests/fixtures/`. Windows tests cover the pure `internal static` CIM→model mappers in `Platform.Windows/Cim/` and run smoke tests on the real machine. `tests/Rigvet.App.Tests` drives the UI through `HeadlessUnitTestSession` via the `Ui.Run(...)` helper, because `[AvaloniaFact]` fails discovery with xunit.v3 4.x.
- **`src/Rigvet.App`**: Avalonia UI. Talks only to Core interfaces; `Program.cs` wires in the platform backend. The start page is always Home (`HomeViewModel`), whose feature tree is built from the sidebar's `NavGroups`.
- **`src/Rigvet.Platform.Windows`**: the Windows implementation of the Core interfaces (CIM mappers in `Cim/`, raw disk access in `DiskAccess/`, the helper launcher in `Helper/`). `Rigvet.Platform.MacOS` / `.Linux` don't exist yet; each will be a sibling project, and each release references only its own platform project. CI's Linux/macOS job is commented out in `ci.yml` until then.
- **Elevated helper**: the same exe relaunched as `rigvet.exe --helper --pipe … --parent … --nonce …` via UAC (`Platform.Windows/Helper/`). The helper is the pipe server (ACL: current user only), checks the client PID and the nonce, and runs only `HelperCommands.Operations` (`format-disk`, `flash-image`, `clean-paths`); each handler validates its payload and re-checks the target itself (`DiskAccess/TargetGuard`), locks volumes via `DiskAccess/RawDisk`, honours `--dry-run`, and writes `%LOCALAPPDATA%\rigvet\audit.log`. The app always runs unelevated and calls it through `Services/HelperRunner`. `--self-test` pings an unelevated helper. Later: Linux pkexec + polkit, macOS SMAppService.
- **`schemas/`**: JSON Schema per report; these are the export format. `tests/fixtures/` holds recorded outputs from real machines.
- Adding a tool = one interface in Core + one implementation per OS + one view.

Windows is first (Linux next, then macOS). Windows data comes from CIM/WMI classes queried **in-process via `Microsoft.Management.Infrastructure`**, and low-level calls use **CsWin32** P/Invoke. Do not host PowerShell in-process (`Microsoft.PowerShell.SDK`). The few cmdlet-only tasks run out-of-process via `powershell.exe -NoProfile -Command -` with the script piped on stdin; never use `-EncodedCommand`.

## Hard rules

- **No network calls on its own.** Network traffic only from a Network tool the user starts (speed test against speed.cloudflare.com, ping, traceroute, DNS lookup, port check) and the Home page's **Check for updates** button (one GET to api.github.com releases/latest, only on click; never automatic). Nothing in the background, no telemetry, no IP/geolocation services. Every call is listed in `PRIVACY.md`.
- **Safety layer** (`Rigvet.Core/Safety/`) must not be bypassable by any UI page or script. Every destructive change must keep its tests passing. Key rules:
  - System/boot disk is always hidden, no override. Only removable media by default; internal disks and targets >2 TB only behind an "advanced" toggle.
  - Identify disks by number **+ serial + size**, re-checked immediately before the first write.
  - Typed confirmation (size or label) plus a 3-second cancellable countdown. Lock and dismount all volumes first; abort if locking fails.
  - Flash verifies by read-back SHA-256. Destructive steps run in the helper, which repeats the checks and writes a local audit log line.
  - Cleanup is scan → user-reviewed plan → executor deletes only planned items. Allow-listed paths only, never follow symlinks/junctions, skip in-use files, prefer Recycle Bin/Trash, no registry cleaning.
- Destructive code is tested only against **virtual disks** (`tests/disk-sandbox/`: VHDX on Windows via `VirtualDisk` in `tests/Rigvet.Platform.Windows.Tests/Sandbox/`; later hdiutil on macOS, loop devices on Linux), never real hardware. Sandbox tests skip unless elevated with `RIGVET_DISK_SANDBOX=1`; CI runs them. `rigvet.exe --dry-run` runs every check and logs every step without writing.
- Report hardware limits honestly: "GPU report" not "GPU health", "link speed test" not cable test, and show "health not available through this adapter" rather than a fake OK for SMART behind USB bridges.

## UI conventions

- Dark theme by default. Colours are named tokens in `Themes/Tokens.Dark.axaml` / `Tokens.Light.axaml`; views never use raw hex. Neutral greys with white text (black on white in light mode); no tinted surfaces. Corners are 2 px (`ControlCornerRadius` in `Styles.axaml`), spacing is tight and utilitarian. Red accent is for focus and primary actions only; destructive buttons (`Classes="danger"`) are outlined with a warning icon so they never look like a primary button. No glow, blur, acrylic or transparency.
- **Flat pages, no floating boxes:** sections (`Border.card`, `Border.banner`) have no fill or box border, only thin horizontal rules, as wide as the section and inset to the page margins (never edge to edge, never vertical). Page titles carry a short red rule (`Border.title-rule`). The website (`site/styles.css`, `site/web/web.css` in rigvet/rigvet.github.io) and the HTML report (`HtmlReportWriter`) follow the same rules.
- Navigation: `SideNav` shows the `NavGroup`s from `MainViewModel` (collapsible **Diagnostics**, **Network tools**, **Storage tools**, **Driver tools**; a group can carry a status note such as "TBD"), each a `ListBox` with its own `Selected`; `Navigate()` keeps exactly one selected across groups. Pages not built yet use the standard `ToolPageViewModel`/`ToolPageView` info page. Storage tool pages live in `ViewModels/Storage/` and `Views/Storage/` and share `Controls/DiskTargetPicker`, `Controls/DestructiveConfirm` (typed confirmation + 3 s countdown) and `Controls/DryRunBanner`; destructive buttons use `Classes="danger"`.
- Icons and flags are vector `StreamGeometry` paths in `Assets/Icons.axaml` (no emoji flags, no image files or icon fonts, no WebView).
- Strings in `Localization/Strings{,.de,.ru}.resx` via the `{l:Tr Key}` markup extension (live switching). Exported HTML reports have their own `Rigvet.Core/Reports/ReportStrings{,.de,.ru}.resx` (a test keeps the keys in step); the app passes its theme, culture and device-check texts through `AppServices.ReportOptions()`. Use a plural-aware formatter (Russian has three plural forms). Layouts must tolerate DE/RU text 20–35% longer. Technical terms (SMART, NVMe, USB, CIM) stay untranslated.
- Performance budget: under 120 MB RAM and near-0% idle CPU on the dashboard (CI-enforced). Pages are created on first open and released on leave; only the visible page polls, and polling stops when minimized.

## Git workflow

- Agents may be credited with a `Co-authored-by:` trailer, but **a human authors, commits, signs and reviews every change. Agents never push or merge.** Agents may create local branches.
- **Working guidance, not enforced** (the only hard gate is CI passing on a PR): every release has its own branch, and work branches off it (skills: `/work-branch`, `/release` to start or finish one, `/ship` to merge, tag and publish, `/release-status` to see where things stand):
  1. `release/X.Y.Z` (no `v`) is created from the latest `main` when work on that version starts. One open release branch at a time; a hotfix is just the next patch release branch.
  2. Work goes on `type/short-description` branches (`feat/`, `fix/`, `docs/`, `refactor/`, `perf/`, `test/`, `ci/`, `chore/`, optionally with an issue number: `fix/42-usb-speed-crash`) **created from the release branch**, never from `main`. PRs target the release branch and are squash-merged.
  3. To release: on the release branch, bump the version everywhere the previous one appears (`Directory.Build.props`, README, CHANGELOG, `CLAUDE.md`, `packaging/windows/rigvet.iss`), finalize the CHANGELOG section, and verify (build, test, format, publish, `--self-test`).
  4. PR `release/X.Y.Z` → `main`, titled `chore(release): vX.Y.Z`, squash-merged so `main` gets one commit per release. Then an annotated `vX.Y.Z` tag on that `main` commit (signed with `-s` once a signing key is set up; none is today). Publishing the draft release makes it Latest. The release branch is kept as the record of that release.
- Commits and PR titles use Conventional Commits (`feat(battery): show cycle count`).
- Releases: SemVer (`0.x` until Windows v1.0); changelog via git-cliff locally; CI builds from the tag and never commits.
