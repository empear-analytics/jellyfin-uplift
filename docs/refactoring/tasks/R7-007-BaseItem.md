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

## 10. Report (round 7, night run)

```
Task: R7-007 (MediaBrowser.Controller/Entities/BaseItem.cs)
Baseline score: 4.04 (matches the task file)
Final score:    8.03 (no split kept)
Steps completed: 16 of 16 (every target method is clear of findings)
Steps reverted:  3 trials, none committed
  - GetMediaSourceName, D on the two version-label blocks before the P step: FLAT (4.30); UP after it (4.32 -> 4.42), committed then
  - IsVisibleStandaloneInternal, ET of the whole checkFolders tail alone: UP 5.73 but the helper kept 2 bumps; G then ET
    measured 5.82 together and was taken as two commits instead
  - Recipe S, media-source group (GetMediaStreams..IsDecimalPoint, 27 functions) to BaseItem.MediaSources.cs: FLAT (8.03);
    the new file scored 9.09 (Overall Code Complexity, Primitive Obsession). Reverted.
Smells left without a recipe:
  - Low Cohesion: no recipe
  - Number of Functions in a Single Module: S blocked. Measured on trial copies: the smell clears only when about 66 of the
    ~155 functions leave the file (trials with 89 and fewer of my grep-counted functions were clear, 94 and more flagged;
    then 8.81, Low Cohesion only). No single themed group is that large (media sources 27, images ~24, metadata refresh and
    owned items ~32, visibility ~12), and S allows one new file per grouping except under the four-file exception, which
    needs every file free of smells, and Low Cohesion stays in BaseItem.cs. Not tried a second grouping for that reason.
Recipes used: D 1, E 8, ET 5, G 1, P 7 (22 commits)
Build: PASS (Jellyfin.sln --no-incremental: 0 errors, 211 warnings, the base count; the 38 in BaseItem.cs are on
       pre-existing public members: CA1002, CA1033, CA1721, CA1819, CA2227)
Tests: Controller PASS after every step (214 passed, 1197 skipped; the 58 BaseItemTests, which cover GetMediaSourceName
       and GetCommonVersionPrefix, run and pass). Integration: first full run, under memory pressure from four parallel
       runs, reported 3 failures (LinkedChildAccess_MatchRecording: collection empty after the 30 s wait;
       WebSocket_MatchRecording; LinkedChildrenMigration_MatchRecording: 10 records instead of 9) and then hung
       (no output for 70 min; stopped). Each of the three passes alone at HEAD. Second full run at HEAD with
       --blame-hang-timeout: 1010 total, 1007 passed, 0 failed, 3 skipped (68 min).
Guard: refactor_guard.py --dedup --base 9284519caa BaseItem.cs PASS (one fewer copy of ' ', from the Recipe D step);
       without --dedup it reports that copy as removed, as expected for D. tests/ unchanged.
Commits: 1405611376 d3be4f5f51 34bf8d991e 9f146fceb7 df2f302ca1 4fe324d15b 01b3ea0ffc ee6e33c9d6 690286b0e2 5739d54470
         a663e53a2e b1ca51465e 132c4bcfaa 77a03d5bb4 53f768cf27 da6c27e172 33b889375d 74723ac30b b35f9d6517 a5948bd2e3
         37c385badc 36e65fb0f5
Candidate recipes (not added tonight, per the coordinator):
  - Recipe S amendment: allow a split into two or three themed files when the only smell the original keeps is Low
    Cohesion (no recipe), so that Number of Functions can clear (BaseItem.cs: media sources + metadata/images, trial 8.81).
  - Recipe S for Low Cohesion directly (as R7-003 proposed): BaseItem's themes share no private field.
Unsure about:
  - Mutation score for this file is unknown (-), and most Controller test cases skip on this machine; the per-step tests
    covered GetMediaSourceName and GetCommonVersionPrefix only. The rest relies on the recipes and the integration run.
  - Several helpers take `item` where the original read `item` that was `this` (RefreshMetadataForOwnedItem,
    OnMetadataChanged): same object, same virtual dispatch.
  - Choosing the next step: the four Complex Conditional predicates were each measured alone (all UP 7.10 -> 7.32) and
    committed one by one.
```
