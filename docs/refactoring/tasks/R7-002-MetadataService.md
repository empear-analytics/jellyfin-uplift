# R7-002 - refactor `MediaBrowser.Providers/Manager/MetadataService.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **2.18** / 10 (Red) |
| Exit target | **10.00** |
| File size | 1515 lines (693 lines of code) |
| Git churn | 279 commits |
| Lane | `MediaBrowser.Providers` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | Constructor Over-Injection, Low Cohesion |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py MediaBrowser.Providers/Manager/MetadataService.cs
```

The score must read 2.18. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Low Cohesion | 3 | none - report it |
| Brain Method | 3 | G, E, P |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Deep, Nested Complexity | 3 | G, CI, CX, XR, EH |
| Overall Code Complexity | 2 | follows the functions |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Complex Conditional | 2 | P |
| Large Method | 2 | E, ET, SS |
| Excess Number of Function Arguments | 2 | CX, PO (a non-private signature only as Recipe PO allows) |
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
| 1 | `RefreshWithProviders` | 761 | - | 5 | 3 | 6 |
| 2 | `MergeBaseItemData` | 1141 | 83 | - | 12 | 6 |
| 3 | `RefreshMetadata` | 89 | 37 | - | 6 | 4 |
| 4 | `GetProviders` | 647 | 15 | 4 | 3 | - |
| 5 | `RefreshMetadata.SaveInternal` | 239 | 12 | 4 | - | 5 |
| 6 | `ExecuteRemoteProviders` | 955 | 13 | 4 | - | - |
| 7 | `EnableUpdateMetadataFromChildren` | 404 | 12 | - | 2 | 3 |
| 8 | `UpdateDateLastMediaAdded` | 509 | 10 | 4 | - | 2 |
| 9 | `UpdateMetadataFromChildren` | 440 | 13 | - | - | 4 |
| 10 | `MergePeople` | 1429 | 12 | - | 2 | - |
| 11 | `BeforeSaveInternal` | 358 | 9 | 4 | - | - |
| 12 | `UpdatePremiereDate` | 543 | 13 | - | - | - |
| 13 | `MergeData` | 1131 | - | - | - | - |
| 14 | `MergeVideoInfo` | 1508 | - | - | - | 2 |
| 15 | `RunCustomProvider` | 930 | - | - | - | - |
| 16 | `MetadataService` | 31 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `RefreshWithProviders` (line 761)

- **Recipe G (guard clauses)** - nesting is 5, target is under 4.
- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 6 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity None): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (7 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(MetadataService): simplify RefreshWithProviders`

### Step 2: `MergeBaseItemData` (line 1141)

- **Recipe E (extract function)** - 12 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 6 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 83): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(MetadataService): simplify MergeBaseItemData`

### Step 3: `RefreshMetadata` (line 89)

- **Recipe E (extract function)** - 6 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 4 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 37): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(MetadataService): simplify RefreshMetadata`

### Step 4: `GetProviders` (line 647)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 15): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(MetadataService): simplify GetProviders`

### Step 5: `RefreshMetadata.SaveInternal` (line 239)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe P (named predicate)** - 5 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 12): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (8 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(MetadataService): simplify RefreshMetadata.SaveInternal`

### Step 6: `ExecuteRemoteProviders` (line 955)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Then, while Complex Method remains** (cyclomatic complexity 13): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (6 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(MetadataService): simplify ExecuteRemoteProviders`

### Step 7: `EnableUpdateMetadataFromChildren` (line 404)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 3 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 12): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(MetadataService): simplify EnableUpdateMetadataFromChildren`

### Step 8: `UpdateDateLastMediaAdded` (line 509)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 10): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(MetadataService): simplify UpdateDateLastMediaAdded`

### Step 9: `UpdateMetadataFromChildren` (line 440)

- **Recipe P (named predicate)** - 4 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 13): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(MetadataService): simplify UpdateMetadataFromChildren`

### Step 10: `MergePeople` (line 1429)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 12): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(MetadataService): simplify MergePeople`

### Step 11: `BeforeSaveInternal` (line 358)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Then, while Complex Method remains** (cyclomatic complexity 9): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(MetadataService): simplify BeforeSaveInternal`

### Step 12: `UpdatePremiereDate` (line 543)

- **Recipes G, E, P** - cyclomatic complexity 13; reduce it with the recipes above as they apply.

Commit message: `refactor(MetadataService): simplify UpdatePremiereDate`

### Step 13: `MergeData` (line 1131)

- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(MetadataService): simplify MergeData`

### Step 14: `MergeVideoInfo` (line 1508)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(MetadataService): simplify MergeVideoInfo`

### Step 15: `RunCustomProvider` (line 930)

- *Excess Number of Function Arguments* (6 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(MetadataService): simplify RunCustomProvider`

### Step 16: `MetadataService` (line 31)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(MetadataService): simplify MetadataService`

### File-level smells

- *Low Cohesion*: no recipe in the playbook. Report it.
- *Overall Code Complexity*: follows the functions

### Final step: re-measure, then stop

Once the score reaches 10.00, **stop**.

## 7. Verification - the fast loop: all four after EVERY step, before committing it

The tools compare your working tree with `HEAD`, so run them before `git commit`. To
re-check a commit you already made, add `--base HEAD~1`.

**1 - the project still builds, warnings included.**

```bash
dotnet build MediaBrowser.Providers/MediaBrowser.Providers.csproj
```

Zero errors, and no new warning in the file you changed. If the step changed another file or a
non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.

**2 - the unit tests of this project still pass.**

```bash
dotnet test tests/Jellyfin.Providers.Tests
```

**3 - no constant was removed or altered.**

```bash
python tools/refactor_guard.py MediaBrowser.Providers/Manager/MetadataService.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.Providers/Manager/MetadataService.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.Providers/Manager/MetadataService.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together MediaBrowser.Providers/Manager/MetadataService.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-002 (MediaBrowser.Providers/Manager/MetadataService.cs)
Baseline score: 2.18
Final score:    <x.xx>
Steps completed: <n> of 16
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```
