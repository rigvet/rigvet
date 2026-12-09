---
name: work-branch
description: Start a work branch (feat/, fix/, docs/, ...) for Rigvet. By convention it branches off the current release/X.Y.Z branch rather than main. Use before starting any change in this repo, or when asked which branch to work on.
---

# Start a work branch

Rigvet's working convention (guidance, not enforced; the only hard gate is CI passing on the PR): `type/short-description` → `release/X.Y.Z` → `main`. Work branches start from the open release branch.

1. Find the open release branch:
   ```sh
   git fetch origin
   git branch -r --list 'origin/release/*' --no-merged origin/main
   git branch --list 'release/*'
   ```
   - Exactly one: use it.
   - None: ask the user whether to start a release branch (`release` skill, **Start**) or branch from `main` this time.
   - Several: ask the user which release the change belongs to.
2. Pick the name: `type/short-description`, optionally with an issue number (`fix/42-usb-speed-crash`). Types: `feat`, `fix`, `docs`, `refactor`, `perf`, `test`, `ci`, `chore`.
3. Create it from the release branch (prefer the remote copy if it exists, so it's up to date):
   ```sh
   git switch -c <type>/<name> origin/release/X.Y.Z   # or the local release/X.Y.Z if it isn't pushed yet
   git branch --unset-upstream                        # don't track the release branch
   ```
   With uncommitted changes in the tree, `git switch` carries them along; say so to the user.
4. Tell the user the branch name and that the pull request should target `release/X.Y.Z`, squash-merged with a Conventional Commits title. It merges once CI passes.

Agents never push or merge; the user does that.
