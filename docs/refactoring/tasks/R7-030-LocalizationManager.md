# R7-030 - refactor `Emby.Server.Implementations/Localization/LocalizationManager.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **5.94** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 772 lines (331 lines of code) |
| Git churn | 155 commits |
| Lane | `Emby.Server.Implementations` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | none |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py Emby.Server.Implementations/Localization/LocalizationManager.cs
```

The score must read 5.94. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Deep, Nested Complexity | 3 | G, CI, CX, XR, EH |
| Overall Code Complexity | 2 | follows the functions |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Complex Conditional | 2 | P |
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
| 1 | `GetSingleRatingScore` | 441 | 20 | - | 3 | 7 |
| 2 | `LoadAll` | 126 | 9 | 5 | 2 | - |
| 3 | `TryGetRatingScoreBySeparator` | 509 | 11 | - | 2 | - |
| 4 | `LoadCultures` | 169 | 11 | - | - | - |
| 5 | `GetParentalRatings` | 292 | 10 | - | - | - |
| 6 | `GetRatingScore` | 374 | 9 | - | - | - |
| 7 | `FindLanguageInfo` | 251 | - | - | - | 3 |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `GetSingleRatingScore` (line 441)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 7 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 20): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(LocalizationManager): simplify GetSingleRatingScore`

### Step 2: `LoadAll` (line 126)

- **Recipe G (guard clauses)** - nesting is 5, target is under 4.
- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 9): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(LocalizationManager): simplify LoadAll`

### Step 3: `TryGetRatingScoreBySeparator` (line 509)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 11): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(LocalizationManager): simplify TryGetRatingScoreBySeparator`

### Step 4: `LoadCultures` (line 169)

- **Recipes G, E, P** - cyclomatic complexity 11; reduce it with the recipes above as they apply.

Commit message: `refactor(LocalizationManager): simplify LoadCultures`

### Step 5: `GetParentalRatings` (line 292)

- **Recipes G, E, P** - cyclomatic complexity 10; reduce it with the recipes above as they apply.

Commit message: `refactor(LocalizationManager): simplify GetParentalRatings`

### Step 6: `GetRatingScore` (line 374)

- **Recipes G, E, P** - cyclomatic complexity 9; reduce it with the recipes above as they apply.

Commit message: `refactor(LocalizationManager): simplify GetRatingScore`

### Step 7: `FindLanguageInfo` (line 251)

- **Recipe P (named predicate)** - 3 complex conditional expression(s).

Commit message: `refactor(LocalizationManager): simplify FindLanguageInfo`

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
python tools/refactor_guard.py Emby.Server.Implementations/Localization/LocalizationManager.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py Emby.Server.Implementations/Localization/LocalizationManager.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- Emby.Server.Implementations/Localization/LocalizationManager.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together Emby.Server.Implementations/Localization/LocalizationManager.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-030 (Emby.Server.Implementations/Localization/LocalizationManager.cs)
Baseline score: 5.94
Final score:    <x.xx>
Steps completed: <n> of 7
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## 10. Report (round 7, night run)

```
Task: R7-030 (Emby.Server.Implementations/Localization/LocalizationManager.cs)
Baseline score: 5.94 (measured 5.94; file unchanged since c38993adb6)
Final score:    9.24
Steps completed: 7 of 7 (each method's Complex Method / Complex Conditional / Deep Nesting cleared; GetSingleRatingScore keeps Bumpy Road, 2 bumps)
Steps reverted:  LoadAll G on both guards (WORSE: cc 9 -> 11, then DOWN 7.17 -> 7.10 after the E step; the stream guard alone was kept);
                 GetSingleRatingScore ET of the country if/else tail (FLAT 9.24: the two bumps move to the new method);
                 GetSingleRatingScore P on one `ratingsDictionary is not null && TryGetValue` copy (FLAT 9.24);
                 PO probe on GetRatingListScore, GetRatingScoreFromAnySystem, ResolveRatingCountryCode together (FLAT 9.24)
Smells left without a recipe:
  - Bumpy Road, GetSingleRatingScore (2 bumps: the countryCode if/else, each branch returning a looked-up value or falling through).
    E cannot move a return; EH needs one constant (or a loop body for its (Returned, Value) form); ET/XL do not apply (FLAT measured).
  - Primitive Obsession: CodeScene now reports it per function ("67 % of all functions have primitive types as arguments", 25 of 37).
    7 frozen public methods and 8 private one-parameter methods (PO needs a run of two) keep at least 15 of 37 (40 %),
    so no PO group can clear it in this file; the 3-method probe was FLAT.
  - String Heavy Function Arguments (55 % of arguments are strings): same cause; at least 16 string arguments sit in frozen public
    or one-parameter methods.
Recipes used: P, ET, E, G, CI
Build: PASS (Jellyfin.sln --no-incremental: 0 errors, 211 warnings, as the base)
Tests: Jellyfin.Server.Implementations.Tests 1075 pass / 44 skipped after every step.
       Integration: 1003 pass, 4 fail, 3 skipped (37 min run under load from other lanes). Failed: WebSocket_MatchRecording (known flaky),
       EpisodeLayouts_MatchRecording, UserViewAcceptanceTests.GroupedAndFolderViews_MatchRecording and PresetViews_MatchRecording
       (BoxSet PremiereDate missing; series name differs). All three classes pass alone (5 of 5). RatingScore and the other
       localization, culture, parental-rating and filter suites passed in the full run.
Guard vs start (9e2b4bd3c0): PASS. tests/ unchanged.
Commits: 2b26034e61 99af8057d6 5a2a240a98 da58eb9764 398011be6c 21664ee30c eb72a97e93 ce5c806a94 dbaf5cba5b bd694922ea 2250ef52de
Unsure about: 21664ee30c (E step 6 form): `string? resolvedCountryCode = null;` is kept and then passed into ResolveRatingCountryCode
              and returned, as step 6 says; it reads oddly but is equivalent.
              ce5c806a94 (CI) moves the whole loop body of LoadCultures, so the call site `if (ReadCultureLine(...)) { continue; }`
              is the last statement of the loop (the shape of the recipe's own example).
Candidate recipes (not added tonight):
  - EH with a (Returned, Value) exit struct outside a loop: a block whose paths return a non-constant value or fall through
    (GetSingleRatingScore, the countryCode if/else; the last Bumpy Road here).
  - Recipe S for Primitive Obsession / String Heavy Function Arguments when frozen public signatures alone keep the file over
    the threshold: a partial-class split (for example the localized-string methods, the rating methods and the culture methods
    in separate files) is the only way to clear them; S's *Use when* does not name these smells.
  - Playbook wording: Recipe PO's threshold note counts primitive arguments; this CodeScene version describes Primitive Obsession
    as the share of functions with a primitive argument (25 of 37 here).
Functional notes (not fixed): LoadAll throws "Invalid resource path" with CountriesPath instead of the rating resource name.
```
