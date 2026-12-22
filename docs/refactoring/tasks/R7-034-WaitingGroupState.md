# R7-034 - refactor `MediaBrowser.Controller/SyncPlay/GroupStates/WaitingGroupState.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **6.20** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 698 lines (312 lines of code) |
| Git churn | 20 commits |
| Lane | `MediaBrowser.Controller` |
| Recipes needed | CI, CX, D, E, EH, ET, G, P, PO, SS, XL, XR |
| Smells without a recipe | none |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py MediaBrowser.Controller/SyncPlay/GroupStates/WaitingGroupState.cs
```

The score must read 6.20. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Brain Method | 3 | G, E, P |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Deep, Nested Complexity | 3 | G, CI, CX, XR, EH |
| Overall Code Complexity | 2 | follows the functions |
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
| 1 | `HandleRequest` | 132 | - | 4 | 4 | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `HandleRequest` (line 132)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe E (extract function)** - 4 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity None): Recipes G, E, P as they apply, one recipe per commit.
- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(WaitingGroupState): simplify HandleRequest`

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
python tools/refactor_guard.py MediaBrowser.Controller/SyncPlay/GroupStates/WaitingGroupState.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.Controller/SyncPlay/GroupStates/WaitingGroupState.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.Controller/SyncPlay/GroupStates/WaitingGroupState.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --dedup --together MediaBrowser.Controller/SyncPlay/GroupStates/WaitingGroupState.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-034 (MediaBrowser.Controller/SyncPlay/GroupStates/WaitingGroupState.cs)
Baseline score: 6.20
Final score:    <x.xx>
Steps completed: <n> of 1
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## 10. Report (round 7, night run)

```
Task: R7-034 (MediaBrowser.Controller/SyncPlay/GroupStates/WaitingGroupState.cs)
Baseline score: 6.20
Final score:    9.38
Steps completed: 1 of 1 (HandleRequest(ReadyGroupRequest): E x3, CX, G; then D x2 over the handlers)
Steps reverted:  1   (G on the Ready handler as the first step: 6.20 -> 7.44, but WORSE, because removing the
                 nesting broke up Brain Method and revealed Complex Method (cc 16), a smell new to the file. Redone
                 as the fifth step, after E and CX had lowered cc: 7.90 -> 8.03 UP)
Smells left without a recipe: Excess Number of Function Arguments (5) on the eleven public override
                 HandleRequest overloads: they implement the abstract members of AbstractGroupState / IGroupState in a
                 plugin package, so their signatures are frozen and Recipe PO does not apply. No other smell is left.
Build: PASS (Jellyfin.sln --no-incremental: 0 errors, 211 warnings, the base count; none in this file)
Tests: PASS. Per step: Jellyfin.Controller.Tests 214 passed / 1197 skipped, and the SyncPlay unit tests of
       Jellyfin.Server.Implementations.Tests (36, including the 12 WaitingGroupStateTests) passed after every step.
       Integration (end of task): 1006 passed, 1 failed, 3 skipped; the failure was
       WebSocketAcceptanceTests.WebSocket_MatchRecording (known flaky under load), which passed when rerun alone.
       The SyncPlay, SyncPlayQueue, SyncPlayRecovery and SyncPlayWaiting acceptance suites passed in the full run.
Commits: f341b5e2b6 66cd9ef138 6f0c5c5f2b 12507c6196 3667fb13bb e6cf1a668f 2a86c8efdc
Scores per step: E ReturnToPausedStateWhenReady 6.25; E GetElapsedTimeSinceReport 6.28; E GetMaxOffsetTicks 6.29;
       CX PauseOrStartPlayback + ReadySessionContext 7.90; G (paused branch returns early) 8.03;
       D SaveInitialState (12 copies) 8.81; D ReturnToPreviousState (4 copies) 9.38.
Coverage: WaitingGroupStateTests (12 unit tests, mostly on the Ready path) and the SyncPlayWaiting / SyncPlay
       acceptance suites (suite-map: 63.6% of the file); mutation score unknown.
Candidate recipes: none needed here. Notes for the playbook owner: (1) Recipe G on an if/else that ends a void
       method (the else body becomes the guard, followed by return;) is the form used here; the recipe's Before shows
       only ifs without else. (2) Breaking up Brain Method can reveal Complex Method, as breaking up Complex Method
       reveals Large Method (Choosing the next step); lowering cc first (E, CX) avoided it.
Unsure about:
  - The two D steps keep the comments of each copy at its call site; the copies differed only in comments
    ("Ignore request and return to previous state." / "Return to old state.").
  - PauseOrStartPlayback takes delayTicks as a plain parameter and assigns it (in the late-resume branch), as the
    original block did; delayTicks is not read after the block in HandleRequest, so the write was never visible there.
  - Not deduplicated: the wrong-playlist-item block of the Buffer and Ready handlers (identical except the local
    name update / updateSession) and the play-queue-update blocks that differ only in PlayQueueUpdateReason;
    CodeScene no longer reports them, so they would score FLAT.
```
