# R7-001 - refactor `Emby.Server.Implementations/Dto/DtoService.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **1.61** / 10 (Red) |
| Exit target | **10.00** |
| File size | 1881 lines (954 lines of code) |
| Git churn | 582 commits |
| Lane | `Emby.Server.Implementations` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, PO, S, SS, XL, XR |
| Smells without a recipe | Constructor Over-Injection |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py Emby.Server.Implementations/Dto/DtoService.cs
```

The score must read 1.61. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Brain Method | 3 | G, E, P |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Deep, Nested Complexity | 3 | G, CI, CX, XR, EH |
| Lines of Code in a Single File | 2 | S (not first) |
| Overall Code Complexity | 2 | follows the functions |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Complex Conditional | 2 | P |
| Large Method | 2 | E, ET, SS |
| Excess Number of Function Arguments | 2 | CX, PO (a non-private signature only as Recipe PO allows) |
| Constructor Over-Injection | 2 | none - report it |

This file also trips **Lines of Code in a Single File**. Splitting it (Recipe S) is never the first step:
work the steps below once, then split when they stall on the file's size, and keep going on the new files.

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
| 1 | `AttachUserSpecificInfo` | 604 | - | 4 | 3 | 2 |
| 2 | `AddInheritedImages` | 1719 | 48 | - | 6 | 30 |
| 3 | `AttachBasicFields` | 1111 | - | 4 | 18 | - |
| 4 | `GetBaseItemDtos` | 159 | - | 4 | 6 | - |
| 5 | `GetBaseItemDtoInternal` | 339 | 21 | - | 2 | - |
| 6 | `AttachPeople` | 890 | 18 | 7 | - | - |
| 7 | `NormalizeMediaSourceContainers` | 467 | 12 | 4 | 2 | - |
| 8 | `GetChildCountSourceIds` | 750 | 13 | - | - | 3 |
| 9 | `GetImageDisplayParent` | 1685 | 12 | - | - | 5 |
| 10 | `GetChildCountBatch` | 714 | - | - | 2 | - |
| 11 | `GetItemByNameDto` | 515 | - | - | - | 2 |
| 12 | `DtoService` | 130 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `AttachUserSpecificInfo` (line 604)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity None): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (8 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(DtoService): simplify AttachUserSpecificInfo`

### Step 2: `AddInheritedImages` (line 1719)

- **Recipe E (extract function)** - 6 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 30 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 48): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(DtoService): simplify AddInheritedImages`

### Step 3: `AttachBasicFields` (line 1111)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe E (extract function)** - 18 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity None): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (7 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(DtoService): simplify AttachBasicFields`

### Step 4: `GetBaseItemDtos` (line 159)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe E (extract function)** - 6 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity None): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(DtoService): simplify GetBaseItemDtos`

### Step 5: `GetBaseItemDtoInternal` (line 339)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 21): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (12 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(DtoService): simplify GetBaseItemDtoInternal`

### Step 6: `AttachPeople` (line 890)

- **Recipe G (guard clauses)** - nesting is 7, target is under 4.
- **Then, while Complex Method remains** (cyclomatic complexity 18): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(DtoService): simplify AttachPeople`

### Step 7: `NormalizeMediaSourceContainers` (line 467)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 12): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(DtoService): simplify NormalizeMediaSourceContainers`

### Step 8: `GetChildCountSourceIds` (line 750)

- **Recipe P (named predicate)** - 3 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 13): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(DtoService): simplify GetChildCountSourceIds`

### Step 9: `GetImageDisplayParent` (line 1685)

- **Recipe P (named predicate)** - 5 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 12): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(DtoService): simplify GetImageDisplayParent`

### Step 10: `GetChildCountBatch` (line 714)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.

Commit message: `refactor(DtoService): simplify GetChildCountBatch`

### Step 11: `GetItemByNameDto` (line 515)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(DtoService): simplify GetItemByNameDto`

### Step 12: `DtoService` (line 130)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(DtoService): simplify DtoService`

### File-level smells

- *Lines of Code in a Single File*: S (not first)
- *Overall Code Complexity*: follows the functions

### Final step: re-measure, then stop

Once the score reaches 10.00, **stop**.

## 7. Verification - the fast loop: all four after EVERY step, before committing it

The tools compare your working tree with `HEAD`, so run them before `git commit`. To
re-check a commit you already made, add `--base HEAD~1`.

**1 - the project still builds, warnings included.**

```bash
dotnet build Emby.Server.Implementations/Emby.Server.Implementations.csproj
```

Zero errors, and no new warning in the file you changed. If the step changed another file or a
non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.

**2 - the unit tests of this project still pass.**

```bash
dotnet test tests/Jellyfin.Server.Implementations.Tests
```

**3 - no constant was removed or altered.**

```bash
python tools/refactor_guard.py Emby.Server.Implementations/Dto/DtoService.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py Emby.Server.Implementations/Dto/DtoService.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- Emby.Server.Implementations/Dto/DtoService.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together Emby.Server.Implementations/Dto/DtoService.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-001 (Emby.Server.Implementations/Dto/DtoService.cs)
Baseline score: 1.61
Final score:    <x.xx>
Steps completed: <n> of 12
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```
