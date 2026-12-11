# R7-003 - refactor `MediaBrowser.Controller/Entities/Folder.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **2.89** / 10 (Red) |
| Exit target | **10.00** |
| File size | 2125 lines (961 lines of code) |
| Git churn | 527 commits |
| Lane | `MediaBrowser.Controller` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | Low Cohesion |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py MediaBrowser.Controller/Entities/Folder.cs
```

The score must read 2.89. If it does not, this file changed after the task was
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
| 1 | `ValidateChildrenInternal2` | 417 | - | 5 | 14 | 8 |
| 2 | `AllowBoxSetCollapsing` | 1333 | 37 | - | - | 2 |
| 3 | `GetLinkedChildren` | 1736 | 15 | 4 | 3 | - |
| 4 | `CollapseBoxSetItemsIfNeeded` | 1201 | 13 | - | - | 5 |
| 5 | `ResolveLinkedChildren` | 1819 | 13 | - | 3 | 2 |
| 6 | `AddChildrenToList` | 1654 | 10 | - | 2 | - |
| 7 | `QueryRecursive` | 993 | 9 | - | - | 4 |
| 8 | `AddChildrenFromCollection` | 1574 | - | - | 2 | - |
| 9 | `CollapseBoxSetItems` | 1256 | 16 | - | - | - |
| 10 | `AddChildren` | 1543 | - | - | - | - |
| 11 | `IsLibraryFolderAccessible` | 402 | - | - | - | 2 |
| 12 | `IsVisible` | 252 | - | - | 2 | - |
| 13 | `RefreshChildMetadata` | 850 | - | - | - | - |
| 14 | `RefreshMetadataRecursive` | 831 | - | - | - | - |
| 15 | `ValidateChildren` | 329 | - | - | - | - |
| 16 | `ValidateChildrenInternal` | 372 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `ValidateChildrenInternal2` (line 417)

- **Recipe G (guard clauses)** - nesting is 5, target is under 4.
- **Recipe E (extract function)** - 14 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 8 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity None): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (7 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(Folder): simplify ValidateChildrenInternal2`

### Step 2: `AllowBoxSetCollapsing` (line 1333)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 37): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(Folder): simplify AllowBoxSetCollapsing`

### Step 3: `GetLinkedChildren` (line 1736)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 15): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(Folder): simplify GetLinkedChildren`

### Step 4: `CollapseBoxSetItemsIfNeeded` (line 1201)

- **Recipe P (named predicate)** - 5 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 13): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (6 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(Folder): simplify CollapseBoxSetItemsIfNeeded`

### Step 5: `ResolveLinkedChildren` (line 1819)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 13): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(Folder): simplify ResolveLinkedChildren`

### Step 6: `AddChildrenToList` (line 1654)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 10): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(Folder): simplify AddChildrenToList`

### Step 7: `QueryRecursive` (line 993)

- **Recipe P (named predicate)** - 4 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 9): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(Folder): simplify QueryRecursive`

### Step 8: `AddChildrenFromCollection` (line 1574)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- *Excess Number of Function Arguments* (7 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(Folder): simplify AddChildrenFromCollection`

### Step 9: `CollapseBoxSetItems` (line 1256)

- **Recipes G, E, P** - cyclomatic complexity 16; reduce it with the recipes above as they apply.

Commit message: `refactor(Folder): simplify CollapseBoxSetItems`

### Step 10: `AddChildren` (line 1543)

- *Excess Number of Function Arguments* (6 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(Folder): simplify AddChildren`

### Step 11: `IsLibraryFolderAccessible` (line 402)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(Folder): simplify IsLibraryFolderAccessible`

### Step 12: `IsVisible` (line 252)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.

Commit message: `refactor(Folder): simplify IsVisible`

### Step 13: `RefreshChildMetadata` (line 850)

- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(Folder): simplify RefreshChildMetadata`

### Step 14: `RefreshMetadataRecursive` (line 831)

- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(Folder): simplify RefreshMetadataRecursive`

### Step 15: `ValidateChildren` (line 329)

- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(Folder): simplify ValidateChildren`

### Step 16: `ValidateChildrenInternal` (line 372)

- *Excess Number of Function Arguments* (7 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(Folder): simplify ValidateChildrenInternal`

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
python tools/refactor_guard.py MediaBrowser.Controller/Entities/Folder.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.Controller/Entities/Folder.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.Controller/Entities/Folder.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together MediaBrowser.Controller/Entities/Folder.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-003 (MediaBrowser.Controller/Entities/Folder.cs)
Baseline score: 2.89
Final score:    <x.xx>
Steps completed: <n> of 16
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```
