# Microsoft Store

Rigvet goes to the Store as an **EXE app**: Partner Center gets the URL of the Inno Setup installer from a GitHub release,
and the Store installs that file silently. It is the same installer as on the website, so the elevated helper, settings
(`%APPDATA%\rigvet`) and the in-app updater behave exactly as in a normal install.

Why not MSIX (for now): a packaged app needs the restricted `allowElevation` capability to start the elevated helper, which
needs a manual Store review and may be refused for a disk tool. Packaged builds would also need their own settings
location and no in-app updater. The EXE route needs none of that, but the files must be signed.

## What CI already checks

Every CI run and every release run builds the installer and runs `test-silent-install.ps1`: a silent per-user install with
the Store's parameters, checks (files, `installed.txt`, the Apps & features entry and its version, the app was **not**
started), then a silent uninstall that must remove everything. The release run does this with the final, signed installer
and adds a **Microsoft Store** section to the run summary with the signature status, the package URL and the parameters.

## Before the first submission

1. **Signing.** The Store accepts EXE installers only when they are signed with a certificate that chains to the Microsoft
   Trusted Root Program; Microsoft's pages also ask for the PE files inside (here `rigvet.exe` and the uninstaller
   `unins000.exe`). Turn on signing as in [SIGNING.md](SIGNING.md). `rigvet.exe` and the installer are then signed;
   the uninstaller still needs Inno Setup's `SignTool` directive (open item, see SIGNING.md).
2. **Partner Center account** (individual or company) at https://partner.microsoft.com/dashboard. Reserve the name "Rigvet".
3. Check the current text of policy 10.2.9 (Store Policies) for EXE/MSI apps; it changes from time to time.

## Submission (Partner Center → Apps and games → New product → EXE or MSI app)

| Field | Value |
|---|---|
| Package URL | `https://github.com/rigvet/rigvet/releases/download/vX.Y.Z/rigvet-X.Y.Z-win-x64-setup.exe` (from the release summary) |
| Architecture | x64 |
| Installer parameters | `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOLAUNCH /CURRENTUSER` |
| Languages | English, German, Russian |
| App type | Free, no in-app purchases |
| Privacy policy | https://github.com/rigvet/rigvet/blob/main/PRIVACY.md |
| Website / support | https://rigvet.github.io/ / https://github.com/rigvet/rigvet/issues |

Store listing: description and screenshots per language, category *Utilities & tools*. Say plainly that Format, Flash image
and Clean up ask for administrator rights (UAC) when they run, and that nothing is sent anywhere unless the user starts a
network tool or presses *Check for updates* (see PRIVACY.md).

`/NOLAUNCH` matters: without it a silent per-user install starts Rigvet afterwards (that is how the in-app updater restarts
the app), which a Store install must not do.

## Each release

- The URL must point at a file that **never changes**. Never re-upload or replace an asset of a published release; ship a
  new version instead. Delete nothing that a Store submission still points at.
- The Store does not update EXE apps. Installed copies update themselves through the in-app updater (allowed for EXE apps),
  so a Store update is only needed for new installs: after publishing the GitHub release, create a new submission with the
  new package URL.
- Pre-releases (`vX.Y.Z-beta.N`) never go to the Store.
