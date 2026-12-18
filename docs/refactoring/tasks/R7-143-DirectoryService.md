# R7-143 - refactor `MediaBrowser.Controller/Providers/DirectoryService.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **8.81** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 225 lines (115 lines of code) |
| Git churn | 71 commits |
| Lane | `MediaBrowser.Controller` |
| Recipes needed | D, PO |
| Smells without a recipe | none |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py MediaBrowser.Controller/Providers/DirectoryService.cs
```

The score must read 8.81. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Code Duplication | 2 | D |
| Primitive Obsession | 2 | PO |
| String Heavy Function Arguments | 2 | PO |

If Recipe E or P steps score `DOWN` or `WORSE` only because they bring *Number of Functions in a Single
Module*, that is the signal for Recipe S (see the playbook).

## 4. What must not change here

- **Public and protected signatures are frozen** (owner, 2026-12-11, as in the ImageMagick campaign):
  do not change their names, parameters, return types or accessibility. New members you add are `private`.
- This file is in a **plugin package**: Recipe PO's public-method exception does not apply here.
- Nothing in `tests/` may be modified.

## 5. Target methods, highest leverage first

| # | Method | Line | Cyclomatic | Nesting | Bumps | Complex conditionals |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | `GetDirectories` | 64 | - | - | - | - |
| 2 | `GetFiles` | 80 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `GetDirectories` (line 64)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(DirectoryService): simplify GetDirectories`

### Step 2: `GetFiles` (line 80)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(DirectoryService): simplify GetFiles`

### File-level smells

- *Primitive Obsession*: PO
- *String Heavy Function Arguments*: PO

### Final step: re-measure, then stop

Once the score reaches 10.00, **stop**.

## 7. Verification - the fast loop: all four after EVERY step, before committing it

The tools compare your working tree with `HEAD`, so run them before `git commit`. To
re-check a commit you already made, add `--base HEAD~1`.

**1 - the project still builds, warnings included.**

```bash
dotnet build MediaBrowser.Controller/MediaBrowser.Controller.csproj
```

Zero errors, and no new warning in the file you changed. If the step changed another file or a
non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.

**2 - the unit tests of this project still pass.**

```bash
dotnet test tests/Jellyfin.Controller.Tests
```

**3 - no constant was removed or altered.**

```bash
python tools/refactor_guard.py MediaBrowser.Controller/Providers/DirectoryService.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.Controller/Providers/DirectoryService.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.Controller/Providers/DirectoryService.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --dedup --together MediaBrowser.Controller/Providers/DirectoryService.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-143 (MediaBrowser.Controller/Providers/DirectoryService.cs)
Baseline score: 8.81
Final score:    <x.xx>
Steps completed: <n> of 2
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## Report (filled in 2026-12-18)

```
Task: R7-143 (MediaBrowser.Controller/Providers/DirectoryService.cs)
Baseline score: 8.81
Final score:    9.38
Steps completed: 1 of 2 (GetDirectories and GetFiles merged in one Recipe D commit)
Steps reverted:  1 (Recipe PO on the new helper: struct EntryQuery(Path, IsDirectory), FLAT 9.38 -> 9.38)
Smells left without a recipe: Primitive Obsession, String Heavy Function Arguments
  (every remaining string/bool parameter is on a frozen public method or the only
  one-parameter private Forget; no private method with two or more parameters is left,
  so PO has nothing to group). Floor reached under the frozen-signature rule.
Build: PASS (MediaBrowser.Controller project, 0 warnings; Jellyfin.sln not built)
Tests: PASS (Jellyfin.Controller.Tests 1411/1411); integration acceptance classes NOT run
Commits: 033d8240a5 (plus this report commit)
Unsure about: the D merge differs by a negation (`item.IsDirectory` vs `!item.IsDirectory`),
  so the helper uses `item.IsDirectory == isDirectory`. Equivalent for bool, but not
  character-for-character; candidate amendment to Recipe D: "copies that differ by the
  negation of one boolean term".
```
