---
name: release-status
description: Show where Rigvet's releases stand - the version on main, open release branches, which tags exist and whether the latest one matches main, and the latest release build. Read-only. Use when asked "where are we with the release", before starting or shipping one, or when a release step failed.
---

# Release status

Read-only; changes nothing. Run, then summarise in a few lines and name the next step (`release` Start/Finish, or `ship`).

```sh
git fetch origin --tags --prune
echo "main:     $(git log -1 --format='%h %s' origin/main)"
echo "version:  $(git show origin/main:Directory.Build.props | grep -o '<Version>[^<]*' | cut -d'>' -f2)"
echo "tags:     $(git tag --sort=-v:refname | head -3 | tr '\n' ' ')"
latest=$(git tag --sort=-v:refname | head -1)
echo "$latest -> $(git log -1 --format='%h %s' "$latest^{commit}")"
git show "$latest:Directory.Build.props" | grep -o '<Version>[^<]*'     # must equal the tag
echo "release branches not merged into main:"; git branch -r --list 'origin/release/*' --no-merged origin/main
echo "local branch: $(git branch --show-current), $(git status --short | wc -l) uncommitted change(s)"
```

Latest build and published release (public API, no token, 60 calls per hour):
```sh
curl -s "https://api.github.com/repos/rigvet/rigvet/actions/workflows/release.yml/runs?per_page=1" | python -c "import json,sys; r=json.load(sys.stdin)['workflow_runs'][0]; print('release build:', r['head_branch'], r['status'], r['conclusion'], r['html_url'])"
curl -s https://api.github.com/repos/rigvet/rigvet/releases/latest | python -c "import json,sys; r=json.load(sys.stdin); print('latest published:', r.get('tag_name'), [a['name'] for a in r.get('assets', [])])"
```

How to read it:
- Version on main is newer than the latest tag → it was merged but not tagged: `ship` step 3.
- Latest tag's `<Version>` differs from the tag → tag on the wrong commit: `ship`, "Fix a tag".
- Latest build `completed failure` → open its URL, find the failing step.
- Build succeeded but "latest published" is older → a draft is waiting: the user publishes it (`ship` step 5).
- A release branch shows as not merged → that release is still in progress.
