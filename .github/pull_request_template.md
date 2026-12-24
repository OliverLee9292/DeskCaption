## What changes, and why

<!-- One subject per pull request. Name the issue if there is one: Fixes #123 -->

## How it was checked

<!-- Tests, and what you tried by hand. For the app: pictures from scripts/app_selftest.ps1 if a window looks different. -->

## Checklist

- [ ] `app\build.ps1 -Test` passes (app), or `ruff check`, `mypy` and `pytest` pass (server)
- [ ] `python scripts/check_repo.py` passes
- [ ] New texts for users are in `Strings.cs`, and changed guides in `docs/en` and `docs/ko`, in both languages
- [ ] Neither the app nor the server writes sound, captions, keys or tokens to a log
- [ ] What is sent or stored did not change, or PRIVACY.md says so now
- [ ] CHANGELOG.md has a line, if users will notice the change
- [ ] I accept the contributor terms in CLA.md, and every commit is signed off (`git commit -s`)
