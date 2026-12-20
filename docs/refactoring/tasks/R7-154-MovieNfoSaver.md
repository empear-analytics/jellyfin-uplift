# R7-154 - refactor `MediaBrowser.XbmcMetadata/Savers/MovieNfoSaver.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **8.95** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 138 lines (64 lines of code) |
| Git churn | 48 commits |
| Lane | `MediaBrowser.XbmcMetadata` |
| Recipes needed | CI, CX, E, EH, ET, P, XL, XR |
| Smells without a recipe | Constructor Over-Injection |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py MediaBrowser.XbmcMetadata/Savers/MovieNfoSaver.cs
```

The score must read 8.95. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Complex Conditional | 2 | P |
| Constructor Over-Injection | 2 | none - report it |

If Recipe E or P steps score `DOWN` or `WORSE` only because they bring *Number of Functions in a Single
Module*, that is the signal for Recipe S (see the playbook).

## 4. What must not change here

- **Public and protected signatures are frozen** (owner, 2026-12-11, as in the ImageMagick campaign):
  do not change their names, parameters, return types or accessibility. New members you add are `private`.
- Recipe PO's public-method exception may apply (see its conditions). Public members may be called
  from the tests or other projects: the solution build at the end of the task tells you if you broke one.
- Nothing in `tests/` may be modified.

## 5. Target methods, highest leverage first

| # | Method | Line | Cyclomatic | Nesting | Bumps | Complex conditionals |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | `GetMovieSavePaths` | 61 | - | - | - | 2 |
| 2 | `IsEnabledFor` | 84 | - | - | - | 2 |
| 3 | `WriteCustomElements` | 93 | - | - | 2 | - |
| 4 | `MovieNfoSaver` | 32 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `GetMovieSavePaths` (line 61)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(MovieNfoSaver): simplify GetMovieSavePaths`

### Step 2: `IsEnabledFor` (line 84)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(MovieNfoSaver): simplify IsEnabledFor`

### Step 3: `WriteCustomElements` (line 93)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.

Commit message: `refactor(MovieNfoSaver): simplify WriteCustomElements`

### Step 4: `MovieNfoSaver` (line 32)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(MovieNfoSaver): simplify MovieNfoSaver`

### Final step: re-measure, then stop

Once the score reaches 10.00, **stop**.

## 7. Verification - the fast loop: all four after EVERY step, before committing it

The tools compare your working tree with `HEAD`, so run them before `git commit`. To
re-check a commit you already made, add `--base HEAD~1`.

**1 - the project still builds, warnings included.**

```bash
dotnet build MediaBrowser.XbmcMetadata/MediaBrowser.XbmcMetadata.csproj
```

Zero errors, and no new warning in the file you changed. If the step changed another file or a
non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.

**2 - the unit tests of this project still pass.**

```bash
dotnet test tests/Jellyfin.XbmcMetadata.Tests
```

**3 - no constant was removed or altered.**

```bash
python tools/refactor_guard.py MediaBrowser.XbmcMetadata/Savers/MovieNfoSaver.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.XbmcMetadata/Savers/MovieNfoSaver.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.XbmcMetadata/Savers/MovieNfoSaver.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together MediaBrowser.XbmcMetadata/Savers/MovieNfoSaver.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-154 (MediaBrowser.XbmcMetadata/Savers/MovieNfoSaver.cs)
Baseline score: 8.95
Final score:    <x.xx>
Steps completed: <n> of 4
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```
