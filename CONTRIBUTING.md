# Contributing to Rigvet

Thanks for helping. For now the only hard rule for merging is that **CI (build and tests) passes on the pull request**. Everything else here is how we work, not something GitHub enforces.

## Authorship and AI

- **A human is the author and committer of every commit**, and a human reviews every change before it merges. Agents never push to the repo or merge pull requests.
- AI tools may be credited with a `Co-authored-by:` trailer in the commit message.
- Commits must be **signed** (SSH or GPG) so GitHub shows them as Verified.
- The pull request template has an "AI helped write this change" box. It's a disclosure, not a penalty.

## Branches

Guidance: every release has its own branch, and work branches off it.

```
main  ◄── release/0.3.0  ◄── feat/battery-history
                         ◄── fix/42-usb-speed-crash
```

- **`main`** holds only released code. Its latest commit is the latest release.
- **`release/X.Y.Z`** is created from `main` when work on that version starts. Usually there's one open release branch; ask a maintainer which one if unsure.
- **Your branch** starts from the release branch (not `main`) and is named `type/short-description`, optionally with an issue number:

```sh
git fetch origin
git switch -c feat/battery-history origin/release/0.3.0
```

| Prefix | For |
| --- | --- |
| `feat/` | A new feature or tool |
| `fix/` | A bug fix |
| `docs/` | Documentation only |
| `refactor/` | Code change with no behaviour change |
| `perf/` | Performance or memory improvement |
| `test/` | Tests only |
| `ci/` | Workflows and build pipeline |
| `chore/` | Dependencies, tooling, housekeeping |

## Commits and pull requests

- Commit messages and PR titles follow [Conventional Commits](https://www.conventionalcommits.org/): `feat(battery): show cycle count`, `fix(flash): re-check disk serial before write`. Mark breaking changes with `!` or a `BREAKING CHANGE:` footer.
- Open your pull request against the release branch (`release/X.Y.Z`) rather than `main`. Pull requests are **squash-merged**, so the PR title becomes the commit on the release branch.
- Ideally only release branches merge into `main`. The one requirement for any merge is passing CI.
- Changes to `src/Rigvet.Core/Safety/` and the Flash, Format and Cleanup code need review from a code owner (see `.github/CODEOWNERS`).

## Building and testing

```sh
dotnet build Rigvet.sln
dotnet test --solution Rigvet.sln
dotnet format Rigvet.sln --verify-no-changes
```

On macOS and Linux, build and test the cross-platform projects only (`tests/Rigvet.Core.Tests`). The Windows backend needs Windows.

Hardware differs wildly. If a report looks wrong on your machine, export it as JSON and attach it to a [hardware report issue](https://github.com/rigvet/rigvet/issues/new?template=hardware-report.yml); it can become a test fixture in `tests/fixtures/`.

## Ground rules for code

- **No network calls on its own.** Traffic only from a Network tool the user starts, or the opt-in update check. A PR that adds a network call must also update [PRIVACY.md](PRIVACY.md).
- The UI talks only to `Rigvet.Core` interfaces, never to OS APIs.
- Anything that writes to a disk goes through the safety layer and is tested against virtual disks only, never real hardware.
- Views use theme tokens, never raw colours. Every user-visible string goes into all three `.resx` files (EN, DE, RU).

## Releases

Guidance for maintainers:

1. When the release branch has everything planned, a maintainer bumps `<Version>` in `Directory.Build.props` (and the version in README and the docs), finalizes `CHANGELOG.md` ([git-cliff](https://git-cliff.org/) helps: `git cliff --tag vX.Y.Z`), and checks the published exe with `rigvet.exe --self-test`.
2. Pull request `release/X.Y.Z` → `main`, titled `chore(release): vX.Y.Z`, squash-merged.
3. Signed tag on that `main` commit: `git tag -s vX.Y.Z -m "Rigvet X.Y.Z"`, then push it. The tag must match `<Version>` (`release.yml` checks this).
4. `release.yml` builds, attests, and uploads to a **draft** GitHub Release. A maintainer checks it and publishes it as **Latest**; the website follows automatically. Betas (`vX.Y.Z-beta.N`, from `release/X.Y.Z-beta.N`) are published as pre-releases.
5. The release branch stays as the record of that release. A fix after a release goes on the next patch release branch, created from `main`.
