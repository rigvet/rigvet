# Architecture

Rigvet is one C# (.NET 10) solution: a shared core and UI, plus one thin backend per OS behind common interfaces. The full rationale is in the design plan; this page is the map.

```
            ┌──────────────────────────┐
            │  Rigvet.App (Avalonia UI) │  views, view models, theme, localization
            └────────────┬─────────────┘
                         │ only Core interfaces
            ┌────────────▼─────────────┐
            │        Rigvet.Core        │  models, IProbe interfaces, smartctl parser,
            │      (no OS calls)       │  report export (JSON/HTML), later: safety layer
            └────────────▲─────────────┘
                         │ implements
   ┌─────────────────────┼──────────────────────┐
   │                     │                      │
Rigvet.Platform.Windows  .Linux (M4)        .MacOS (M5)
 CIM/WMI + CsWin32      sysfs + commands   system_profiler, diskutil, IOKit
```

## Projects

| Project | Role |
| --- | --- |
| `src/Rigvet.Core` | Records in `Models/` (they match `schemas/`), interfaces in `Abstractions/`, `Smart/` (runs and parses `smartctl --json`), `Reports/` (JSON via source-generated System.Text.Json, self-contained HTML). No OS-specific code. Trim and AOT compatible. |
| `src/Rigvet.App` | Avalonia 12 UI, MVVM with CommunityToolkit.Mvvm. Picks the backend in `Program.cs`: the Windows backend on Windows, `UnsupportedPlatformBackend` elsewhere. |
| `src/Rigvet.Platform.Windows` | Implements every probe. CIM classes are queried in-process through `Microsoft.Management.Infrastructure` (the same classes the PowerShell storage/network cmdlets read). Low-level calls such as USB hub IOCTLs use CsWin32-generated P/Invoke. |
| `tests/*` | xunit v3. Core tests use recorded fixtures in `tests/fixtures/`; Windows tests cover the CIM-to-model mappers and run smoke tests against the real machine. |

Each release references only its own platform project (the App's `.csproj` adds the Windows reference only when building on Windows).

## Probes

Every read-only tool is an `IProbe<TReport>` returning `ProbeResult<TReport>`. Probes don't throw for expected conditions: missing hardware is `Unavailable`, missing rights is `NeedsElevation`, an OS without an implementation is `Unsupported`. The UI shows a message card for each status, so one failing probe never breaks a page.

The dashboard polls `ILiveMetricsProbe`, which is cheap (no CIM), and only while the dashboard is visible and the window isn't minimized.

## Admin rights

The app always starts as a normal user. For now, data that needs admin (SMART, other users' network ports) shows a **Restart as administrator** button that relaunches the app through UAC. From M2, privileged and destructive work moves to `Rigvet.Helper`, a separate elevated process with a fixed command list that validates every argument itself.

## Reports and schemas

Every export is wrapped in a `ReportEnvelope` (`schema`, `schemaVersion`, `appVersion`, `capturedAt`, `os`, ...). `schemas/<key>.schema.json` describes each one, and a test validates exporter output against the schemas. Change a model, change its schema.

## Memory and CPU budget

Target: under 120 MB RAM and near 0% CPU idle on the dashboard. Pages are created when first opened and released on leave; only the visible page polls. No animations beyond short transitions, vector icons only, no WebView, workstation non-concurrent GC.
