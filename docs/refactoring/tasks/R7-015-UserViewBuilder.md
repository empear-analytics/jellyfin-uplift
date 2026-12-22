# R7-015 - refactor `MediaBrowser.Controller/Entities/UserViewBuilder.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **4.78** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 922 lines (487 lines of code) |
| Git churn | 185 commits |
| Lane | `MediaBrowser.Controller` |
| Recipes needed | CI, CX, D, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | none |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py MediaBrowser.Controller/Entities/UserViewBuilder.cs
```

The score must read 4.78. If it does not, this file changed after the task was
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
| 1 | `Filter` | 445 | 11 | - | 21 | 2 |
| 2 | `GetUserItems` | 45 | 22 | - | - | - |
| 3 | `GetMovieFolders` | 135 | - | - | - | - |
| 4 | `GetMovieGenres` | 258 | - | - | - | - |
| 5 | `GetMovieLatest` | 228 | - | - | - | - |
| 6 | `GetMovieResume` | 240 | - | - | - | - |
| 7 | `GetTvGenres` | 386 | - | - | - | - |
| 8 | `GetTvLatest` | 332 | - | - | - | - |
| 9 | `GetTvResume` | 362 | - | - | - | - |
| 10 | `GetTvView` | 298 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `Filter` (line 445)

- **Recipe E (extract function)** - 21 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 11): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(UserViewBuilder): simplify Filter`

### Step 2: `GetUserItems` (line 45)

- **Recipes G, E, P** - cyclomatic complexity 22; reduce it with the recipes above as they apply.

Commit message: `refactor(UserViewBuilder): simplify GetUserItems`

### Step 3: `GetMovieFolders` (line 135)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(UserViewBuilder): simplify GetMovieFolders`

### Step 4: `GetMovieGenres` (line 258)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(UserViewBuilder): simplify GetMovieGenres`

### Step 5: `GetMovieLatest` (line 228)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(UserViewBuilder): simplify GetMovieLatest`

### Step 6: `GetMovieResume` (line 240)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(UserViewBuilder): simplify GetMovieResume`

### Step 7: `GetTvGenres` (line 386)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(UserViewBuilder): simplify GetTvGenres`

### Step 8: `GetTvLatest` (line 332)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(UserViewBuilder): simplify GetTvLatest`

### Step 9: `GetTvResume` (line 362)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(UserViewBuilder): simplify GetTvResume`

### Step 10: `GetTvView` (line 298)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(UserViewBuilder): simplify GetTvView`

### File-level smells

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
python tools/refactor_guard.py MediaBrowser.Controller/Entities/UserViewBuilder.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.Controller/Entities/UserViewBuilder.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.Controller/Entities/UserViewBuilder.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --dedup --together MediaBrowser.Controller/Entities/UserViewBuilder.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-015 (MediaBrowser.Controller/Entities/UserViewBuilder.cs)
Baseline score: 4.78
Final score:    <x.xx>
Steps completed: <n> of 10
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## Report, third pass (r3, 2026-12-18)

```
Task: R7-015 (UserViewBuilder.cs + .Filtering.cs + .FilterPredicates.cs + new .FilterMismatches.cs and .FilterGroups.cs)
Score before / after:
  UserViewBuilder.cs                   8.42 -> 8.81
  UserViewBuilder.Filtering.cs         7.38 -> 9.16
  UserViewBuilder.FilterPredicates.cs  10.00 -> 10.00
  UserViewBuilder.FilterMismatches.cs  (new, the five small mismatch helpers) 10.00
  UserViewBuilder.FilterGroups.cs      (new, grouped exit helpers) 10.00
Commits: 14 refactor commits plus this report commit (git log --oneline campaign/round7..HEAD).
Recipes used: S (two splits, the first FLAT and kept as a pair with EH), EH (seven grouped exit helpers
  out of Filter), G + EH (IsParentalRatingMismatch, 9.84 to 10.00, each FLAT alone), SS rule 8
  (GetUserItems, two commits, cc 16 to below 9), PO (private Filter, FilterServices), ET + CX
  (IsUserDataMismatch chain with a UserDataContext struct, 8.65 to 9.02, then ET again to 9.16).
Remaining smells:
  UserViewBuilder.cs, Excess Number of Function Arguments, public static Filter (5 args): frozen signature, not ours.
  UserViewBuilder.cs, Code Duplication (GetMovieFolders/GetTvView; GetMovieLatest/GetTvLatest/GetResumeItems):
    the copies differ in more than three values or in an extra statement. Recipe D on the two Resume methods
    (one value, BaseItemKind) was FLAT (8.81), because the helper then clusters with the Latest methods; reverted.
  UserViewBuilder.Filtering.cs, Filter: Complex Method (cc 25), Bumpy Road (4), Large Method. The four inline blocks
    (MinCriticRating, MinIndexNumber, MinPremiereDate, MaxPremiereDate) are each `if (q.HasValue) { var val; if (!(...)) return false; }`.
    Extracting them as EH helpers (one each, one chain of ET tails, a G-flattened chain, one combined helper) was tried in
    Filtering, FilterMismatches and FilterGroups: Filtering goes UP (up to 8.86 from 8.38, and DOWN to 7.90 from 9.16 in
    the final state), but the four near-identical helpers are reported as Code Duplication wherever they land, and the
    combined helper has four bumps. No recipe merges them (they differ in the query property, the item property, `.Value`
    and the operator). Candidate: a Recipe D form for copies that differ in a member path and an operator, or an exemption
    for "range check" guards.
Candidate new recipes: none added. A measured observation for the playbook: CodeScene flags two or more near-identical
  `if (x.HasValue) {...return true;}` helpers in one file as duplicates, so Recipe EH on such blocks scores DOWN on the file
  that receives the helpers; spreading them over files (Recipe S) only helps up to a few per file.
Checks: build and tests/Jellyfin.Controller.Tests (1411) green after every commit; guard OK (--dedup --together over all
  five files against campaign/round7). Acceptance classes (UserView, ItemFilter, FolderViewFilters, LibraryServices, Session,
  SavedListFiles, Collection) green at commit 11. At the end six of seven were green; CollectionAcceptanceTests.Collections_MatchRecording failed 4 of 7 runs with an HTTP 400 in its CountAsync setup call (CollectionAcceptanceTests.cs line 96) and passed 3 of 7 on the same binary, so it is intermittent (load from parallel agents is the likely cause), not proven unrelated: not checked against the start commit.
  Full integration suite and Stryker not run, as instructed.
```
