# Third-party components

| Component | License | Use |
| --- | --- | --- |
| [Avalonia](https://github.com/AvaloniaUI/Avalonia) (incl. Avalonia.Desktop, Themes.Fluent, Fonts.Inter) | MIT | UI framework |
| [Inter](https://github.com/rsms/inter) font (via Avalonia.Fonts.Inter) | SIL OFL 1.1 | UI font |
| [SkiaSharp](https://github.com/mono/SkiaSharp) / [HarfBuzzSharp](https://github.com/mono/SkiaSharp) (Avalonia dependencies) | MIT | Rendering |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MIT | MVVM source generators |
| [SmartFormat](https://github.com/axuno/SmartFormat) | MIT | Plural-aware string formatting |
| [Microsoft.Management.Infrastructure](https://www.nuget.org/packages/Microsoft.Management.Infrastructure) | MIT | CIM/WMI queries on Windows |
| [CsWin32](https://github.com/microsoft/CsWin32) | MIT | Build-time P/Invoke generator (not shipped) |
| [.NET runtime](https://github.com/dotnet/runtime) | MIT | Runtime (bundled in self-contained builds) |

## Optional external program

| Program | License | Use |
| --- | --- | --- |
| [smartmontools](https://www.smartmontools.org/) (`smartctl`) | GPL-2.0-or-later | Drive health. Rigvet does **not** bundle it yet; if it's installed (or placed in a `smartmontools/` folder next to `rigvet.exe`), Rigvet runs it as a separate program. A later version will ship a pinned build in `vendor/smartmontools/` with hashes and its license text. |

Test-only packages (xunit, Microsoft.NET.Test.Sdk, and similar) are not shipped.
