# R7-007 - refactor `MediaBrowser.Controller/Entities/BaseItem.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **4.04** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 3091 lines (1314 lines of code) |
| Git churn | 729 commits |
| Lane | `MediaBrowser.Controller` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, S, SS, XL, XR |
| Smells without a recipe | Low Cohesion |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py MediaBrowser.Controller/Entities/BaseItem.cs
```

The score must read 4.04. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Low Cohesion | 3 | none - report it |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Deep, Nested Complexity | 3 | G, CI, CX, XR, EH |
| Number of Functions in a Single Module | 2 | S (not first) |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Complex Conditional | 2 | P |
| Large Method | 2 | E, ET, SS |

This file also trips **Number of Functions in a Single Module**. Splitting it (Recipe S) is never the first step:
work the steps below once, then split when they stall on the file's size, and keep going on the new files.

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
| 1 | `GetMediaSourceName` | 1289 | 22 | 4 | 4 | 2 |
| 2 | `GetVersionInfo` | 1197 | 23 | 4 | 3 | - |
| 3 | `AddImages` | 2530 | 11 | 4 | 2 | 2 |
| 4 | `RefreshExtras` | 1632 | 16 | - | 2 | 5 |
| 5 | `GetCommonVersionPrefix` | 1419 | 14 | - | 4 | 2 |
| 6 | `IsVisibleStandaloneInternal` | 1541 | 10 | - | 2 | - |
| 7 | `RefreshMetadataForOwnedItem` | 2796 | 11 | - | - | - |
| 8 | `IsParentalAllowed` | 1865 | 10 | - | - | - |
| 9 | `IsVisibleViaTags` | 1951 | 9 | - | - | - |
| 10 | `FindLinkedChild` | 2108 | - | - | 3 | - |
| 11 | `GetClientTypeName` | 2054 | - | - | - | 4 |
| 12 | `GetImageIndex` | 2475 | - | - | 2 | - |
| 13 | `GetMediaSources` | 1156 | - | - | 2 | - |
| 14 | `IsDecimalPoint` | 1476 | - | - | - | 2 |
| 15 | `OnMetadataChanged` | 2935 | - | - | 2 | - |
| 16 | `RefreshedOwnedItems` | 1617 | - | - | - | 2 |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `GetMediaSourceName` (line 1289)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe E (extract function)** - 4 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 22): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BaseItem): simplify GetMediaSourceName`

### Step 2: `GetVersionInfo` (line 1197)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 23): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BaseItem): simplify GetVersionInfo`

### Step 3: `AddImages` (line 2530)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 11): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BaseItem): simplify AddImages`

### Step 4: `RefreshExtras` (line 1632)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 5 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 16): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BaseItem): simplify RefreshExtras`

### Step 5: `GetCommonVersionPrefix` (line 1419)

- **Recipe E (extract function)** - 4 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 14): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BaseItem): simplify GetCommonVersionPrefix`

### Step 6: `IsVisibleStandaloneInternal` (line 1541)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 10): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BaseItem): simplify IsVisibleStandaloneInternal`

### Step 7: `RefreshMetadataForOwnedItem` (line 2796)

- **Recipes G, E, P** - cyclomatic complexity 11; reduce it with the recipes above as they apply.

Commit message: `refactor(BaseItem): simplify RefreshMetadataForOwnedItem`

### Step 8: `IsParentalAllowed` (line 1865)

- **Recipes G, E, P** - cyclomatic complexity 10; reduce it with the recipes above as they apply.

Commit message: `refactor(BaseItem): simplify IsParentalAllowed`

### Step 9: `IsVisibleViaTags` (line 1951)

- **Recipes G, E, P** - cyclomatic complexity 9; reduce it with the recipes above as they apply.

Commit message: `refactor(BaseItem): simplify IsVisibleViaTags`

### Step 10: `FindLinkedChild` (line 2108)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.

Commit message: `refactor(BaseItem): simplify FindLinkedChild`

### Step 11: `GetClientTypeName` (line 2054)

- **Recipe P (named predicate)** - 4 complex conditional expression(s).

Commit message: `refactor(BaseItem): simplify GetClientTypeName`

### Step 12: `GetImageIndex` (line 2475)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.

Commit message: `refactor(BaseItem): simplify GetImageIndex`

### Step 13: `GetMediaSources` (line 1156)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.

Commit message: `refactor(BaseItem): simplify GetMediaSources`

### Step 14: `IsDecimalPoint` (line 1476)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(BaseItem): simplify IsDecimalPoint`

### Step 15: `OnMetadataChanged` (line 2935)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.

Commit message: `refactor(BaseItem): simplify OnMetadataChanged`

### Step 16: `RefreshedOwnedItems` (line 1617)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(BaseItem): simplify RefreshedOwnedItems`

### File-level smells

- *Low Cohesion*: no recipe in the playbook. Report it.
- *Number of Functions in a Single Module*: S (not first)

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
python tools/refactor_guard.py MediaBrowser.Controller/Entities/BaseItem.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.Controller/Entities/BaseItem.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.Controller/Entities/BaseItem.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together MediaBrowser.Controller/Entities/BaseItem.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-007 (MediaBrowser.Controller/Entities/BaseItem.cs)
Baseline score: 4.04
Final score:    <x.xx>
Steps completed: <n> of 16
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```
