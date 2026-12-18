# R7-035 - refactor `Jellyfin.Server.Implementations/FullSystemBackup/BackupService.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **6.22** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 611 lines (336 lines of code) |
| Git churn | 17 commits |
| Lane | `Jellyfin.Server.Implementations` |
| Recipes needed | CI, CX, D, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | Constructor Over-Injection |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py Jellyfin.Server.Implementations/FullSystemBackup/BackupService.cs
```

The score must read 6.22. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Deep, Nested Complexity | 3 | G, CI, CX, XR, EH |
| Overall Code Complexity | 2 | follows the functions |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Complex Conditional | 2 | P |
| Code Duplication | 2 | D |
| Large Method | 2 | E, ET, SS |
| Constructor Over-Injection | 2 | none - report it |
| Primitive Obsession | 2 | PO |
| String Heavy Function Arguments | 2 | PO |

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
| 1 | `RestoreBackupAsync` | 88 | 16 | 4 | 3 | - |
| 2 | `CreateBackupAsync` | 269 | 18 | - | 2 | - |
| 3 | `RestoreBackupAsync.CopyDirectory` | 126 | 9 | - | - | 2 |
| 4 | `Map` | 580 | - | - | - | - |
| 5 | `BackupService` | 56 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `RestoreBackupAsync` (line 88)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 16): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BackupService): simplify RestoreBackupAsync`

### Step 2: `CreateBackupAsync` (line 269)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 18): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BackupService): simplify CreateBackupAsync`

### Step 3: `RestoreBackupAsync.CopyDirectory` (line 126)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 9): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BackupService): simplify RestoreBackupAsync.CopyDirectory`

### Step 4: `Map` (line 580)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(BackupService): simplify Map`

### Step 5: `BackupService` (line 56)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(BackupService): simplify BackupService`

### File-level smells

- *Overall Code Complexity*: follows the functions
- *Primitive Obsession*: PO
- *String Heavy Function Arguments*: PO

### Final step: re-measure, then stop

Once the score reaches 10.00, **stop**.

## 7. Verification - the fast loop: all four after EVERY step, before committing it

The tools compare your working tree with `HEAD`, so run them before `git commit`. To
re-check a commit you already made, add `--base HEAD~1`.

**1 - the project still builds, warnings included.**

```bash
dotnet build Jellyfin.Server.Implementations/Jellyfin.Server.Implementations.csproj
```

Zero errors, and no new warning in the file you changed. If the step changed another file or a
non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.

**2 - the unit tests of this project still pass.**

```bash
dotnet test tests/Jellyfin.Server.Implementations.Tests
```

**3 - no constant was removed or altered.**

```bash
python tools/refactor_guard.py Jellyfin.Server.Implementations/FullSystemBackup/BackupService.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py Jellyfin.Server.Implementations/FullSystemBackup/BackupService.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- Jellyfin.Server.Implementations/FullSystemBackup/BackupService.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --dedup --together Jellyfin.Server.Implementations/FullSystemBackup/BackupService.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-035 (Jellyfin.Server.Implementations/FullSystemBackup/BackupService.cs)
Baseline score: 6.22
Final score:    <x.xx>
Steps completed: <n> of 5
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```
