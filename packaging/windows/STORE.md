# Microsoft Store

Rigvet goes to the Store as the **store edition**: an MSIX of the limited build, which never asks for administrator
rights (no Format, no Flash image, no system-folder cleanup) and is updated by the Store. The full version stays on
GitHub and the website as the portable exe and the installer. Design and the exact differences:
[docs/limited-edition.md](../../docs/limited-edition.md).

Every release builds `rigvet-X.Y.Z-win-x64-store.msix` next to the other files. It is **unsigned**: Partner Center signs
packages on upload, so no code-signing certificate is needed for the Store.

## What CI already checks

CI and every release run publish the limited exe (`-p:RigvetEdition=Limited`), self-test it, pack the MSIX
(`build-msix.ps1`) and install it (`test-msix.ps1`: signs a copy with a throwaway certificate, installs it, runs the
packaged exe's `--self-test`, which must say `edition: Limited` and pass, then removes it again). The release run adds a
**Microsoft Store** section to its summary.

## Before the first submission

1. **Partner Center account** (individual or company) at https://partner.microsoft.com/dashboard. Reserve the name "Rigvet".
2. On the app's **Product identity** page, copy three values into repository variables (Settings → Secrets and
   variables → Actions → Variables):
   - `RIGVET_STORE_IDENTITY` = *Package/Identity/Name*
   - `RIGVET_STORE_PUBLISHER` = *Package/Identity/Publisher* (`CN=...`)
   - `RIGVET_STORE_PUBLISHER_NAME` = *Package/Properties/PublisherDisplayName*

   Without them the MSIX uses placeholders (`Rigvet.Rigvet`, `CN=Rigvet`): it builds and installs in CI, but Partner
   Center rejects the upload. The next release after setting them produces an uploadable package.
3. Store listing per language (English, German, Russian): description, screenshots, category *Utilities & tools*,
   privacy policy https://github.com/rigvet/rigvet/blob/main/PRIVACY.md, website https://rigvet.github.io/. Say plainly
   that this is the edition without administrator rights and that the full version is free on the website, as the app's
   Home page does.
4. Capability declaration: the package asks for `runFullTrust` only (a desktop app). Explain it as "desktop app that reads
   hardware information through Windows management interfaces"; no `allowElevation`.

## Each release

- After publishing the GitHub release, start a new submission in Partner Center and upload
  `rigvet-X.Y.Z-win-x64-store.msix` under **Packages**. The Store updates installed copies itself; the store edition has
  no update check of its own.
- MSIX versions are `X.Y.Z.0`; each submission must be higher than the last one. Pre-releases never go to the Store.
- Never replace an asset of a published release (the website, SHA256SUMS and the attestation point at it).

## If a review objects

- **Raw drive reads** (SMART through `smartctl`, disk inventory): these work without administrator rights where Windows
  allows; if a reviewer objects, hide them behind `AppEdition` like the other admin features.
- **Network tools**: started by the user only; listed in PRIVACY.md.
