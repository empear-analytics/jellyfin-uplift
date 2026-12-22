# R7-174 - refactor `src/Jellyfin.Database/Jellyfin.Database.Implementations/DescendantQueryHelper.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **9.09** / 10 (Green) |
| Exit target | **10.00** |
| File size | 429 lines (193 lines of code) |
| Git churn | 14 commits |
| Lane | `src/Jellyfin.Database` |
| Recipes needed | CI, CX, D, E, ET, G, OR, P, SS, XL, XR |
| Smells without a recipe | none |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py src/Jellyfin.Database/Jellyfin.Database.Implementations/DescendantQueryHelper.cs
```

The score must read 9.09. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Code Duplication | 2 | D |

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
| 1 | `ResolveLinkedRoots` | 378 | 9 | - | - | - |
| 2 | `GetAllDescendantIdsBatch` | 107 | - | - | - | - |
| 3 | `GetOwnedDescendantIdsBatch` | 151 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `ResolveLinkedRoots` (line 378)

- **Recipes G, E, P** - cyclomatic complexity 9; reduce it with the recipes above as they apply.

Commit message: `refactor(DescendantQueryHelper): simplify ResolveLinkedRoots`

### Step 2: `GetAllDescendantIdsBatch` (line 107)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(DescendantQueryHelper): simplify GetAllDescendantIdsBatch`

### Step 3: `GetOwnedDescendantIdsBatch` (line 151)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(DescendantQueryHelper): simplify GetOwnedDescendantIdsBatch`

### Final step: re-measure, then stop

Once the score reaches 10.00, **stop**.

## 7. Verification - the fast loop: all four after EVERY step, before committing it

The tools compare your working tree with `HEAD`, so run them before `git commit`. To
re-check a commit you already made, add `--base HEAD~1`.

**1 - the project still builds, warnings included.**

```bash
dotnet build src/Jellyfin.Database/Jellyfin.Database.Implementations/Jellyfin.Database.Implementations.csproj
```

Zero errors, and no new warning in the file you changed. If the step changed another file or a
non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.

**2 - the unit tests of this project still pass.**

```bash
# this project has no unit-test project: the build and the guard are the only per-step checks
```

**3 - no constant was removed or altered.**

```bash
python tools/refactor_guard.py src/Jellyfin.Database/Jellyfin.Database.Implementations/DescendantQueryHelper.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py src/Jellyfin.Database/Jellyfin.Database.Implementations/DescendantQueryHelper.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- src/Jellyfin.Database/Jellyfin.Database.Implementations/DescendantQueryHelper.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --dedup --together src/Jellyfin.Database/Jellyfin.Database.Implementations/DescendantQueryHelper.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-174 (src/Jellyfin.Database/Jellyfin.Database.Implementations/DescendantQueryHelper.cs)
Baseline score: 9.09
Final score:    <x.xx>
Steps completed: <n> of 3
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```
