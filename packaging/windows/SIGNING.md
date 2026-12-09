# Code signing

Release builds are unsigned until signing is set up, so Windows SmartScreen warns on first run ("Windows protected your PC").
`release.yml` has two signing steps, **Sign rigvet.exe** (before the installer is built, so the installer contains the signed
exe) and **Sign installer**. Both are skipped unless signing is switched on.

## Turning it on (Azure Trusted Signing)

1. Create an Azure Trusted Signing account and a certificate profile (Public Trust; identity validation for an individual or
   organisation), and an app registration (service principal) with the *Trusted Signing Certificate Profile Signer* role on it.
2. In the GitHub repository → Settings → Secrets and variables → Actions, add:
   - **Secrets:** `AZURE_TENANT_ID`, `AZURE_CLIENT_ID`, `AZURE_CLIENT_SECRET` (the app registration).
   - **Variables:** `RIGVET_SIGNING_ENDPOINT` (e.g. `https://weu.codesigning.azure.net/`), `RIGVET_SIGNING_ACCOUNT`,
     `RIGVET_SIGNING_PROFILE`, and finally `RIGVET_SIGNING` = `azure` to switch signing on.
3. Tag the next release as usual. The draft's files are then signed and timestamped; `SHA256SUMS` and the build attestation
   are computed after signing.

Notes:
- The uninstaller inside the installer stays unsigned for now (needs Inno Setup's `SignTool` directive with the same
  credentials); SmartScreen only checks the files people download. The Microsoft Store may ask for every PE file to be
  signed, so this is needed before a Store submission (see [STORE.md](STORE.md)).
- Signing is also the prerequisite for the Store at all: it accepts EXE installers only when they are signed with a trusted
  certificate. The release run's **Microsoft Store** summary shows whether both files came out signed.
- The in-app updater verifies the installer's SHA-256 against the release's `SHA256SUMS`. Once releases are signed, it could
  also check the Authenticode signature (WinVerifyTrust) before running the installer.
