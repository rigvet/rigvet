---
name: ship
description: Ship a prepared Rigvet release - merge release/X.Y.Z into main, tag vX.Y.Z on main, watch the release build, and check the draft has the installer, the portable exe and SHA256SUMS before it is published. Also fixes a tag on the wrong commit ("tag already exists", "tag does not match <Version>"). Use after the `release` skill's Finish step, or when tagging or publishing a release.
---

# Ship a release

Input: version `X.Y.Z`. Precondition: `release/X.Y.Z` has the `chore(release): vX.Y.Z` commit (the `release` skill, Finish). See that skill for the setup facts (no signing key, maybe no `gh`). Push and merge only when the user asked for it in this conversation; otherwise print these commands for them.

## 1. Check before touching anything

```sh
git fetch origin --tags
git switch release/X.Y.Z && git status --short                     # must be clean
grep -o '<Version>[^<]*' Directory.Build.props                     # must be X.Y.Z
git merge-base --is-ancestor origin/main HEAD && echo "main is behind the release branch: OK"
git ls-remote --tags origin vX.Y.Z                                  # must print nothing (else see "Fix a tag")
```
If `origin/main` is not an ancestor, someone merged into main meanwhile: `git merge origin/main` on the release branch, re-run the release skill's verify step, commit, and check again.

## 2. Merge into main

Preferred (keeps the PR record and CI on the PR):
- Push: `git push -u origin release/X.Y.Z`
- With `gh`: `gh pr create --base main --head release/X.Y.Z --title "chore(release): vX.Y.Z" --body-file <notes>` then, once checks pass, `gh pr merge --squash --delete-branch=false`.
- Without `gh`: the user opens `https://github.com/rigvet/rigvet/compare/main...release/X.Y.Z?expand=1`, creates the PR and squash-merges it once CI is green.

Direct (when the user asked the agent to do the whole release and no PR tooling is available): main must only move forward, never be rewritten.
```sh
git push -u origin release/X.Y.Z
git push origin release/X.Y.Z:main          # fast-forward only; refused if main has moved (then go back to step 1)
```
Never use `--force` on main.

## 3. Tag main

```sh
git switch main && git pull --ff-only origin main
grep -o '<Version>[^<]*' Directory.Build.props        # X.Y.Z, or stop: the tag would fail the release check
git tag -a vX.Y.Z -m "Rigvet X.Y.Z"
git push origin vX.Y.Z
```

## 4. Watch the build and check the draft

`release.yml` checks the tag against `<Version>`, tests, publishes, self-tests the exe, builds the installer with Inno Setup and creates a **draft** release. It takes about 10 minutes.
- With `gh`: `gh run watch $(gh run list --workflow release.yml --limit 1 --json databaseId --jq '.[0].databaseId')`, then `gh release view vX.Y.Z --json isDraft,assets --jq '.isDraft, .assets[].name'`.
- Without `gh` (public API, no token; sparingly):
  ```sh
  curl -s "https://api.github.com/repos/rigvet/rigvet/actions/workflows/release.yml/runs?per_page=1" | python -c "import json,sys; r=json.load(sys.stdin)['workflow_runs'][0]; print(r['head_branch'], r['status'], r['conclusion'], r['html_url'])"
  ```
  Drafts are invisible without a token, so the user checks the assets on https://github.com/rigvet/rigvet/releases.

The draft must have exactly: `rigvet-X.Y.Z-win-x64-setup.exe`, `rigvet-X.Y.Z-win-x64-portable.exe`, `SHA256SUMS`. If the run failed, read the failing step in the run log, fix on the release branch, and see "Fix a tag".

## 5. Publish

The user opens the draft (Releases page → Edit on vX.Y.Z), leaves "Set as a pre-release" unticked and "Set as the latest release" ticked, and presses **Publish release** (`gh release edit vX.Y.Z --draft=false --latest` does the same). Publishing triggers `site.yml`, which asks rigvet/rigvet.github.io to rebuild the website's download links (or the site's daily run picks it up if `SITE_DISPATCH_TOKEN` isn't set). Afterwards these must answer 200/302:
```sh
curl -sI -o /dev/null -w "%{http_code}\n" https://github.com/rigvet/rigvet/releases/download/vX.Y.Z/rigvet-X.Y.Z-win-x64-setup.exe
curl -sI -o /dev/null -w "%{http_code}\n" https://github.com/rigvet/rigvet/releases/download/vX.Y.Z/rigvet-X.Y.Z-win-x64-portable.exe
```
Keep the `release/X.Y.Z` branch; it is the record of the release.

## Fix a tag

"fatal: tag 'vX.Y.Z' already exists", or the build says "Tag X.Y.Z does not match <Version>": the tag points at the wrong commit. Move it to the current main:
```sh
git fetch origin --tags
git tag -d vX.Y.Z                       # local
git push origin :refs/tags/vX.Y.Z       # remote (an error here only means it was never pushed)
```
If the failed run created a draft release, the user deletes that draft on the Releases page first. Then repeat step 3. Never move a tag of a **published** release; ship a new patch version instead.
