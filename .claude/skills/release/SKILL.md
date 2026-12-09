---
name: release
description: Start or finish a Rigvet release. "Start" creates release/X.Y.Z from main; "finish" bumps the version everywhere, finalizes the CHANGELOG, verifies the published exe and commits the bump on the release branch. Then the `ship` skill merges it into main and tags it. Use when asked to start, prepare, cut, finish or ship a release.
---

# Release

Flow (guidance; the only hard gate is CI passing): work branches → `release/X.Y.Z` → `main` → tag `vX.Y.Z` → `release.yml` builds a **draft** GitHub Release (installer, portable exe, SHA256SUMS) → publishing the draft makes it Latest and redeploys the website.

Facts about this setup that the commands below rely on:
- **No signing key is configured** (`git config --get user.signingkey` is empty; past commits are unsigned). Don't use `git commit -S` or `git tag -s`: they fail with "gpg failed to sign the data". Use plain commits and **annotated** tags (`git tag -a`). If a key gets configured later, `-S`/`-s` can come back.
- **The GitHub CLI may not be installed.** Check with `command -v gh`. Without it, give the user the web links (PR: `https://github.com/rigvet/rigvet/compare/main...release/X.Y.Z?expand=1`; drafts: `https://github.com/rigvet/rigvet/releases`).
- Pushing, merging and tagging are the user's by default (CLAUDE.md). Do them only when the user asks in this conversation ("do the release for me"); otherwise prepare everything and print the exact commands.
- Unauthenticated GitHub API calls are limited to 60 per hour; use them sparingly (status checks), and never read tokens out of the credential store.

## Start (new version)

1. Version: ask if not given (SemVer, `0.x` until Windows v1.0; patch = fixes, minor = features).
2. Make sure the previous release is fully merged and tagged: run the `release-status` skill, or at least
   ```sh
   git fetch origin --tags
   git show origin/main:Directory.Build.props | grep -o '<Version>[^<]*'   # must be the previous version
   git ls-remote --tags origin "v<previous>"                                 # must exist
   ```
3. Create the branch from the latest main:
   ```sh
   git switch -c release/X.Y.Z origin/main && git branch --unset-upstream
   ```
4. Add a `## [Unreleased]` section at the top of CHANGELOG.md if there isn't one. Work goes on branches from the release branch (`work-branch` skill), or straight on it for a one-person release.
5. Push it when the user wants it on GitHub: `git push -u origin release/X.Y.Z`.

## Finish (prepare the release commit)

On `release/X.Y.Z`, with every change for the release merged into it:

1. **Bump the version** everywhere the previous one appears (not older CHANGELOG sections):
   ```sh
   git grep -n "<previous>" -- Directory.Build.props README.md CLAUDE.md packaging/windows/rigvet.iss
   sed -i 's/<previous-escaped>/X.Y.Z/g' Directory.Build.props README.md CLAUDE.md packaging/windows/rigvet.iss
   ```
   Escape the dots in the old version for sed (`0\.2\.7`). Check the diff: only version strings and download URLs may change.
2. **CHANGELOG:** turn `## [Unreleased]` into `## [X.Y.Z] - YYYY-MM-DD`, keep the one-line summary, and add the Downloads list right under it:
   ```markdown
   ### Downloads

   - Installer: [rigvet-X.Y.Z-win-x64-setup.exe](https://github.com/rigvet/rigvet/releases/download/vX.Y.Z/rigvet-X.Y.Z-win-x64-setup.exe)
   - Portable: [rigvet-X.Y.Z-win-x64-portable.exe](https://github.com/rigvet/rigvet/releases/download/vX.Y.Z/rigvet-X.Y.Z-win-x64-portable.exe)
   - Microsoft Store package: [rigvet-X.Y.Z-win-x64-store.msix](https://github.com/rigvet/rigvet/releases/download/vX.Y.Z/rigvet-X.Y.Z-win-x64-store.msix)
   - Checksums: [SHA256SUMS](https://github.com/rigvet/rigvet/releases/download/vX.Y.Z/SHA256SUMS)
   ```
   `release.yml` uses this section as the release notes.
3. **Verify**; everything must pass:
   ```sh
   dotnet build Rigvet.sln                         # 0 warnings
   dotnet test --solution Rigvet.sln
   dotnet format Rigvet.sln --verify-no-changes
   dotnet publish src/Rigvet.App -c Release -r win-x64 -o artifacts/win-x64
   artifacts/win-x64/rigvet.exe --self-test <scratchpad>/self-test.txt   # exit 0, first line shows X.Y.Z, last line PASS
   ```
   If Inno Setup is installed (`ISCC.exe` under `Program Files (x86)\Inno Setup 6`), also build the installer once: `ISCC /DAppVersion=X.Y.Z packaging/windows/rigvet.iss`. CI builds it anyway.
4. **Commit** on the release branch (Conventional Commits, Co-Authored-By trailer when an agent prepared it):
   ```sh
   git add -A && git commit -m "chore(release): vX.Y.Z"
   ```
   Review `git status` first: nothing from `artifacts/` or the scratchpad may be staged.
5. Continue with the **`ship`** skill (merge into main, tag, publish).
