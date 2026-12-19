# R7-096 - refactor `MediaBrowser.Controller/Entities/Video.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **8.15** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 886 lines (403 lines of code) |
| Git churn | 196 commits |
| Lane | `MediaBrowser.Controller` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | none |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py MediaBrowser.Controller/Entities/Video.cs
```

The score must read 8.15. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Complex Conditional | 2 | P |
| Excess Number of Function Arguments | 2 | CX, PO (a non-private signature only as Recipe PO allows) |
| Primitive Obsession | 2 | PO |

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
| 1 | `PropagatePlayedState` | 370 | 12 | - | 3 | 2 |
| 2 | `RefreshMetadataForOwnedVideo` | 636 | 9 | - | 2 | - |
| 3 | `GetUserDataKeys` | 293 | - | - | 2 | - |
| 4 | `RefreshMetadataForVersions` | 578 | - | - | 2 | - |
| 5 | `RefreshedOwnedItems` | 528 | - | - | 2 | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `PropagatePlayedState` (line 370)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 12): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(Video): simplify PropagatePlayedState`

### Step 2: `RefreshMetadataForOwnedVideo` (line 636)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 9): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(Video): simplify RefreshMetadataForOwnedVideo`

### Step 3: `GetUserDataKeys` (line 293)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.

Commit message: `refactor(Video): simplify GetUserDataKeys`

### Step 4: `RefreshMetadataForVersions` (line 578)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.

Commit message: `refactor(Video): simplify RefreshMetadataForVersions`

### Step 5: `RefreshedOwnedItems` (line 528)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.

Commit message: `refactor(Video): simplify RefreshedOwnedItems`

### File-level smells

- *Primitive Obsession*: PO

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
python tools/refactor_guard.py MediaBrowser.Controller/Entities/Video.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.Controller/Entities/Video.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.Controller/Entities/Video.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together MediaBrowser.Controller/Entities/Video.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-096 (MediaBrowser.Controller/Entities/Video.cs)
Baseline score: 8.15
Final score:    <x.xx>
Steps completed: <n> of 5
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## 10. Report (round 7, night run)

```
Task: R7-096 (MediaBrowser.Controller/Entities/Video.cs)
Baseline score: 8.15
Final score:    9.84
Steps completed: 4 of 5 (steps 1 to 4 and the file-level Primitive Obsession; step 5, RefreshedOwnedItems, blocked)
Steps reverted:  2   (step 4: also extracting the block that creates a missing alternate version brought Low
                 Cohesion, 9.38 -> 8.41 DOWN, so only the linked-child block was kept; step 5: each E extraction
                 of RefreshedOwnedItems, alone or both, brought Low Cohesion, 9.53 -> 8.54 and later 9.84 -> 8.81
                 DOWN. A probe with a trivial private method showed that any one more method brings Low Cohesion.)
Smells left without a recipe: Bumpy Road Ahead on RefreshedOwnedItems (2 bumps): every extracting recipe (E, ET,
                 XL) adds a method, and one more method brings Low Cohesion (DOWN). No other smell is left.
Build: PASS (Jellyfin.sln --no-incremental: 0 errors, 211 warnings, the base count; none in this file)
Tests: Per step: Jellyfin.Controller.Tests 214 passed / 1197 skipped after every step.
       Integration (end of task): 1006 passed, 1 failed, 3 skipped; the failure was
       SchedulesDirectErrorAcceptanceTests.SchedulesDirectErrors_MatchRecording (a guide refresh "Cancelled"
       instead of "Completed" in a 37-minute run under load; Live TV, which Video does not drive); it passed when rerun alone (1 passed).
       The alternate-version, multi-part, media-source and library-scan acceptance suites passed in the full run.
Commits: 67da007cb9 1a48fae360 c3e3f48b5f 0f6c9614c3 62c680c933 df0ba76b34 9f2f122af1 a421a75eec
Scores per step: P HasNoAlternateVersions 8.23; CI ApplyPlayedStateToVersion 8.41 (chosen over E on the played
       branch, 8.25, and E plus CI on the else branch, 8.25); E MarkVersionPlayed 8.54 (PropagatePlayedState done);
       E RemoveOrphanedOwnedVideo + EnsureExpectedVideoType 8.95; PO OwnedVideoSource(copyTitleMetadata, path) on
       the five-argument RefreshMetadataForOwnedVideo 9.24 (the run (path, itemType) measured the same; this one
       can be shared); E GetUserDataKeys branches 9.38; E LinkLocalAlternateVersion 9.53; PO group
       (RefreshMetadataForVersions shares OwnedVideoSource, RemoveOrphanedOwnedVideo takes OwnedVideoKey), each
       alone FLAT 9.53, together 9.84 and Primitive Obsession cleared.
Coverage: no unit test covers Video directly; the acceptance suites of the integration tests drive it.
       Mutation score unknown.
Candidate recipes (not added tonight; measured, not committed):
  1. Recipe S for Low Cohesion: when every extraction scores DOWN only because one more method brings Low
     Cohesion, a split. Measured: moving GetExtraOwnerIds, GetOwnedVersionIds, GetOwnerIdForExtra and
     MatchedVersionNameLength to Video.Extras.cs (Video made partial) is FLAT (9.84), and with the first E step of
     RefreshedOwnedItems on top Video.cs reaches 10.00 and Video.Extras.cs scores 10.00. Recipe S's Use when names
     only Number of Functions and Overall Code Complexity, so this was not applied.
  2. Recipe G for Bumpy Road on the tail of a method: the last bump of RefreshedOwnedItems is
     if (IsFileProtocol && SupportsOwnedItems) { ... } return hasChanges; inverted to
     if (!(IsFileProtocol && SupportsOwnedItems)) { return hasChanges; } it scores 10.00 with no new method. Not
     applied: Recipe G's Use when is Deep, Nested Complexity, and the unnested local tasks then clashes with the
     tasks of the earlier IsStacked block (CS0136), so it also needs a local renamed, which no recipe allows.
Unsure about:
  - The four-argument private RefreshMetadataForOwnedVideo hides the protected BaseItem method of the same
    signature (new); it was left unchanged on purpose: changing its signature would make the calls in
    RefreshMetadataForVersions bind to the base method. RefreshMetadataForVersions therefore still calls it with
    parts.CopyTitleMetadata and parts.Path rather than forwarding the struct.
  - Commits 3 and 8 change helpers created earlier in the task (ApplyPlayedStateToVersion,
    RemoveOrphanedOwnedVideo); their messages name the step they belong to.
```
