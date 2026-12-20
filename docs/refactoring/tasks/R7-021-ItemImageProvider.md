# R7-021 - refactor `MediaBrowser.Providers/Manager/ItemImageProvider.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **5.54** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 752 lines (362 lines of code) |
| Git churn | 152 commits |
| Lane | `MediaBrowser.Providers` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | none |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py MediaBrowser.Providers/Manager/ItemImageProvider.cs
```

The score must read 5.54. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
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
- Recipe PO's public-method exception may apply (see its conditions). Public members may be called
  from the tests or other projects: the solution build at the end of the task tells you if you broke one.
- Nothing in `tests/` may be modified.

## 5. Target methods, highest leverage first

| # | Method | Line | Cyclomatic | Nesting | Bumps | Complex conditionals |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | `RefreshFromProvider` | 189 | 15 | 5 | 2 | 6 |
| 2 | `DownloadMultiImages` | 668 | 20 | - | 2 | - |
| 3 | `MergeImages` | 440 | 19 | 4 | 4 | 2 |
| 4 | `RemoveImages` | 74 | 10 | - | 2 | 4 |
| 5 | `DownloadImage` | 552 | 13 | - | - | - |
| 6 | `PruneImages` | 376 | 10 | - | 2 | - |
| 7 | `RefreshImages` | 141 | 9 | - | - | - |
| 8 | `ContainsImages` | 362 | - | - | - | 2 |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `RefreshFromProvider` (line 189)

- **Recipe G (guard clauses)** - nesting is 5, target is under 4.
- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 6 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 15): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (8 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ItemImageProvider): simplify RefreshFromProvider`

### Step 2: `DownloadMultiImages` (line 668)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 20): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (9 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ItemImageProvider): simplify DownloadMultiImages`

### Step 3: `MergeImages` (line 440)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe E (extract function)** - 4 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 19): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(ItemImageProvider): simplify MergeImages`

### Step 4: `RemoveImages` (line 74)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 4 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 10): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(ItemImageProvider): simplify RemoveImages`

### Step 5: `DownloadImage` (line 552)

- **Recipes G, E, P** - cyclomatic complexity 13; reduce it with the recipes above as they apply.
- *Excess Number of Function Arguments* (7 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ItemImageProvider): simplify DownloadImage`

### Step 6: `PruneImages` (line 376)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 10): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(ItemImageProvider): simplify PruneImages`

### Step 7: `RefreshImages` (line 141)

- **Recipes G, E, P** - cyclomatic complexity 9; reduce it with the recipes above as they apply.
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ItemImageProvider): simplify RefreshImages`

### Step 8: `ContainsImages` (line 362)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(ItemImageProvider): simplify ContainsImages`

### File-level smells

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
python tools/refactor_guard.py MediaBrowser.Providers/Manager/ItemImageProvider.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.Providers/Manager/ItemImageProvider.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.Providers/Manager/ItemImageProvider.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together MediaBrowser.Providers/Manager/ItemImageProvider.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-021 (MediaBrowser.Providers/Manager/ItemImageProvider.cs)
Baseline score: 5.54
Final score:    <x.xx>
Steps completed: <n> of 8
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## 10. Report (round 7, night run)

```
Task: R7-021 (MediaBrowser.Providers/Manager/ItemImageProvider.cs)
Baseline score: 5.54
Final score:    8.65 (ItemImageProvider.cs); ItemImageProvider.Download.cs 9.04
Steps completed: 8 of 8 (every method got at least one UP step; stopped at the 25-commit limit)
Steps reverted:  none committed and reverted; measured and not kept: G on MergeImages (WORSE, cc 19 -> 20),
                 Recipe D reuse of IsImageMissingOrReplaced in the dynamic RefreshFromProvider overload
                 (DOWN 8.17 -> 7.97 and 8.28 -> 8.26, although it removed a Complex Conditional; it scored UP
                 once the block sat in RefreshDynamicImage), CI on the stub block of DownloadMultiImages (FLAT),
                 a second extraction from PruneImages (FLAT once the first had landed), PO on both
                 RefreshFromProvider overloads (FLAT: the frozen RefreshImages keeps the category)
Smells left without a recipe:
  - RefreshFromProvider (remote overload): Bumpy Road 2 bumps, Complex Method cc 13. The singular-image loop
    assigns `minWidth`, a local declared unassigned before the loop and reassigned after it; no recipe
    moves a non-tail block that writes such a dead local (ET step 4 covers tails only).
  - DownloadMultiImages (Download.cs): Complex Method cc 13. The loop body mixes `continue` and `break`
    inside try/catch with `await`; CI forbids `break`, XR forbids `await`, EH forbids `break`.
  - Excess Number of Function Arguments: RefreshImages 5 (public, called from tests: frozen);
    RefreshFromProvider 7 and 8 (PO possible, but FLAT while RefreshImages keeps the category).
  - Overall Code Complexity in both files (follows the functions above).
Recipes used: P, E, CI, CX, D, S, PO
Build: PASS (Jellyfin.sln --no-incremental: 0 errors, 211 warnings = base)
Tests: PASS (Jellyfin.Providers.Tests 513/513 per step; Jellyfin.Server.Integration.Tests:
       1001 pass, 6 fail, 3 skipped in 3 h 23 min with four lanes' integration runs on the machine at once
       (memory exhausted): LinkedChildrenMigration_MatchRecording, EditedPlaylistFiles_MatchRecording,
       ScannedPlaylists_MatchRecording, CollectionXml_MatchRecording, WebSocket_MatchRecording,
       EncodedRecordings_MatchRecording; all six pass rerun at HEAD under the integration lock (6/6, 48 s):
       load, not this change)
Commits: 55f9a5bdc3 d8453e0d3f 8b584b8b9c 932d753f4b 377845f253 ef4535cedb d00fee74c6 e7909ff715 c6ab487382
         24699b0a41 77007fcdf0 9a4e93bb1b 8c813b48a4 2b8abc50f5 c1cc292cd7 ab1c13747f 8d1ecbc519 20362c390a
         1572b51354 fcdf1d7397 7c81c6ae5c 2586181a09 92bd2e4dd8 107da83be8 988d38ed45
Candidate recipes: (1) a block that writes an outer local whose value is dead after it (reassigned before
  any read) moves with the local declared inside the helper, as ET step 4 does for tails
  (RefreshFromProvider remote, `minWidth`); (2) a loop-body block that mixes `continue` and `break` (with
  `await`) returns a three-way result (fall through / continue / break) to the call site
  (DownloadMultiImages, DownloadImage).
Unsure about: Steps chosen by measuring candidates first ("Choosing the next step"), because single steps
  in task order were often FLAT or DOWN (the score moves non-monotonically: removing a smell instance
  sometimes scored DOWN). IsRemovableImage (P) replaces two identical conditions of RemoveImages with one
  predicate in one commit. DynamicImageRefreshContext (CX) is built once before the loop that holds the
  block, not inside it. The D step in RefreshDynamicImage passes context members, not plain variables, to
  IsImageMissingOrReplaced. RecordProviderFailure takes IImageProvider (provider.Name is declared only
  there). The split copies the original's using list. Known-flaky
  MergeImages_StoredTimeTruncatedToMicroseconds_NoChange(Backdrop, 2) failed three times in per-step runs
  (static BaseItem.FileSystem); it passed alone and in a full rerun each time.
```
