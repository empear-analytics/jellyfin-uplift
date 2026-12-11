# R7-033 - refactor `Jellyfin.Api/Controllers/LibraryController.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **6.14** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 1088 lines (621 lines of code) |
| Git churn | 95 commits |
| Lane | `Jellyfin.Api` |
| Recipes needed | CI, CX, D, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | Constructor Over-Injection |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py Jellyfin.Api/Controllers/LibraryController.cs
```

The score must read 6.14. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Overall Code Complexity | 2 | follows the functions |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Complex Conditional | 2 | P |
| Code Duplication | 2 | D |
| Large Method | 2 | E, ET, SS |
| Excess Number of Function Arguments | 2 | CX, PO (a non-private signature only as Recipe PO allows) |
| Constructor Over-Injection | 2 | none - report it |
| Primitive Obsession | 2 | PO |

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
| 1 | `GetThemeSongs` | 150 | 10 | - | - | - |
| 2 | `GetThemeVideos` | 224 | 10 | - | - | - |
| 3 | `GetDownload` | 673 | 10 | - | 3 | - |
| 4 | `IsImageFetcherEnabledByDefault` | 1067 | 10 | - | - | - |
| 5 | `GetSimilarItems` | 807 | - | - | - | 2 |
| 6 | `GetRepresentativeItemTypes` | 1016 | 12 | - | - | - |
| 7 | `DeleteItems` | 410 | 9 | - | - | - |
| 8 | `GetItemCollections` | 738 | - | - | - | - |
| 9 | `GetLibraryOptionsInfo` | 866 | - | - | - | - |
| 10 | `GetThemeMedia` | 296 | - | - | - | - |
| 11 | `IsMetadataFetcherEnabledByDefault` | 1047 | - | - | - | - |
| 12 | `LibraryController` | 76 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `GetThemeSongs` (line 150)

- **Recipes G, E, P** - cyclomatic complexity 10; reduce it with the recipes above as they apply.
- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(LibraryController): simplify GetThemeSongs`

### Step 2: `GetThemeVideos` (line 224)

- **Recipes G, E, P** - cyclomatic complexity 10; reduce it with the recipes above as they apply.
- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(LibraryController): simplify GetThemeVideos`

### Step 3: `GetDownload` (line 673)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 10): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(LibraryController): simplify GetDownload`

### Step 4: `IsImageFetcherEnabledByDefault` (line 1067)

- **Recipes G, E, P** - cyclomatic complexity 10; reduce it with the recipes above as they apply.
- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(LibraryController): simplify IsImageFetcherEnabledByDefault`

### Step 5: `GetSimilarItems` (line 807)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- *Excess Number of Function Arguments* (6 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(LibraryController): simplify GetSimilarItems`

### Step 6: `GetRepresentativeItemTypes` (line 1016)

- **Recipes G, E, P** - cyclomatic complexity 12; reduce it with the recipes above as they apply.

Commit message: `refactor(LibraryController): simplify GetRepresentativeItemTypes`

### Step 7: `DeleteItems` (line 410)

- **Recipes G, E, P** - cyclomatic complexity 9; reduce it with the recipes above as they apply.

Commit message: `refactor(LibraryController): simplify DeleteItems`

### Step 8: `GetItemCollections` (line 738)

- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(LibraryController): simplify GetItemCollections`

### Step 9: `GetLibraryOptionsInfo` (line 866)


Commit message: `refactor(LibraryController): simplify GetLibraryOptionsInfo`

### Step 10: `GetThemeMedia` (line 296)

- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(LibraryController): simplify GetThemeMedia`

### Step 11: `IsMetadataFetcherEnabledByDefault` (line 1047)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(LibraryController): simplify IsMetadataFetcherEnabledByDefault`

### Step 12: `LibraryController` (line 76)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(LibraryController): simplify LibraryController`

### File-level smells

- *Overall Code Complexity*: follows the functions
- *Primitive Obsession*: PO

### Final step: re-measure, then stop

Once the score reaches 10.00, **stop**.

## 7. Verification - the fast loop: all four after EVERY step, before committing it

The tools compare your working tree with `HEAD`, so run them before `git commit`. To
re-check a commit you already made, add `--base HEAD~1`.

**1 - the project still builds, warnings included.**

```bash
dotnet build Jellyfin.Api/Jellyfin.Api.csproj
```

Zero errors, and no new warning in the file you changed. If the step changed another file or a
non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.

**2 - the unit tests of this project still pass.**

```bash
dotnet test tests/Jellyfin.Api.Tests
```

**3 - no constant was removed or altered.**

```bash
python tools/refactor_guard.py Jellyfin.Api/Controllers/LibraryController.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py Jellyfin.Api/Controllers/LibraryController.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- Jellyfin.Api/Controllers/LibraryController.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --dedup --together Jellyfin.Api/Controllers/LibraryController.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-033 (Jellyfin.Api/Controllers/LibraryController.cs)
Baseline score: 6.14
Final score:    <x.xx>
Steps completed: <n> of 12
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```
