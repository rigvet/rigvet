# Limited edition (no administrator rights)

Status: planned for 0.4.2, branch `feat/msix-limited-edition`.

## Goal

A second build of Rigvet that never asks for administrator rights, shipped as an MSIX for the Microsoft Store (signed by
the Store) next to the portable exe and the installer in every release. Same code, same pages, minus everything that needs
elevation, with a short, friendly note that this is not the full version and where to get it.

The same idea carries to macOS (Mac App Store, sandboxed) and Linux (Flatpak/Snap): one switch at build time, one place in
Core that takes elevation away, and each OS only adds its own package format.

## Design

**One build switch.** `dotnet publish -p:RigvetEdition=Limited` (default `Full`). It is stamped into the exe as assembly
metadata and read once at startup as `AppEdition` (Core, `Abstractions/AppEdition.cs`). A Full build can preview the
limited one with `--limited`; a Limited build has no way back.

**Core takes elevation away, not the UI.** In the Limited edition the platform backend is wrapped in
`LimitedPlatformBackend` (Core): every probe is passed through, but `Elevation` can never restart elevated and `Helper`
is never supported (it throws `NotSupported`). So even a page that forgot about the edition cannot reach the helper, and
`--helper` is refused at startup. This is OS-independent and is what a macOS or Linux limited build reuses as is.

**What the UI changes** (all keyed on `AppEdition`, in one place: `EditionFeatures` in the app):

| Full | Limited |
|---|---|
| Format, Flash image, Audit log pages | not in the sidebar or the Home feature list |
| Clean up: ordinary and administrator items | ordinary items only |
| "Restart as administrator" buttons | hidden (the backend says it cannot) |
| Dashboard "not elevated" banner | hidden |
| Home: Check for updates (downloads the installer) | hidden: the Store updates the app |
| - | Home: note "Store edition, runs without administrator rights; the full version is free at rigvet.github.io" |

Everything read-only stays, including the cards that say a value needs administrator rights (they then just explain it).

**Settings** go to `%APPDATA%\rigvet`, as in the installed version: the MSIX contains `installed.txt`.

## Packaging (Windows)

- `packaging/windows/msix/AppxManifest.xml`: full-trust desktop app (`runFullTrust` only, no `allowElevation`), x64,
  Windows 10 1809+, version `X.Y.Z.0`. Identity name and publisher come from Partner Center (repository variables
  `RIGVET_STORE_IDENTITY`, `RIGVET_STORE_PUBLISHER`, `RIGVET_STORE_PUBLISHER_NAME`); placeholders until the account exists.
- `packaging/windows/build-msix.ps1`: stages the limited `rigvet.exe`, licence files and `installed.txt`, renders the
  logos from `packaging/icon/rigvet-256.png`, fills in the manifest and runs MakeAppx (Windows SDK, or a pinned
  `Microsoft.Windows.SDK.BuildTools` from nuget.org when the SDK is missing). Output is **unsigned**: the Store signs it.
- `packaging/windows/test-msix.ps1` (CI, elevated): signs a copy with a throwaway certificate, installs it, runs the
  packaged exe's `--self-test` (must report `edition: Limited` and `PASS`), uninstalls, removes the certificate.
- Release asset: `rigvet-X.Y.Z-win-x64-store.msix`, in `SHA256SUMS` and the build attestation. It is for the Store
  upload; people install the Store version from the Store.

## CI / release

`ci.yml` and `release.yml` publish the limited exe, self-test it, build and test the MSIX. `site.yml` checks every file in
`SHA256SUMS`, so the new asset is covered.

## Later

- macOS: `RigvetEdition=Limited` + `.app`/`.pkg` for the Mac App Store (sandbox entitlements), no SMAppService helper.
- Linux: `RigvetEdition=Limited` + Flatpak manifest, no pkexec helper.
- If a Store review ever objects to raw disk reads (SMART via `smartctl`), move that behind `AppEdition` too.
