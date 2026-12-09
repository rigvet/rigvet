## What and why

<!-- What does this change do, and why? Link the issue: Fixes #123 -->

## How it was tested

<!-- Which OS / hardware? Unit tests, fixtures, manual run? -->

## Checklist

- [ ] PR title follows Conventional Commits (`feat(scope): ...`, `fix(scope): ...`)
- [ ] No new network calls (or PRIVACY.md is updated)
- [ ] New UI strings added to all three `.resx` files (EN, DE, RU)
- [ ] Views use theme tokens, no raw colours
- [ ] Anything that writes to disk goes through the safety layer and is tested on virtual disks only
- [ ] Report models changed? `schemas/` updated to match
- [ ] AI helped write this change
