# R7-012 - refactor `Emby.Server.Implementations/Session/SessionManager.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **4.48** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 2285 lines (1140 lines of code) |
| Git churn | 371 commits |
| Lane | `Emby.Server.Implementations` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, PO, S, SS, XL, XR |
| Smells without a recipe | Constructor Over-Injection |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py Emby.Server.Implementations/Session/SessionManager.cs
```

The score must read 4.48. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Deep, Nested Complexity | 3 | G, CI, CX, XR, EH |
| Number of Functions in a Single Module | 2 | S (not first) |
| Overall Code Complexity | 2 | follows the functions |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Complex Conditional | 2 | P |
| Large Method | 2 | E, ET, SS |
| Excess Number of Function Arguments | 2 | CX, PO (a non-private signature only as Recipe PO allows) |
| Constructor Over-Injection | 2 | none - report it |
| Primitive Obsession | 2 | PO |

This file also trips **Number of Functions in a Single Module**. Splitting it (Recipe S) is never the first step:
work the steps below once, then split when they stall on the file's size, and keep going on the new files.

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
| 1 | `GetSessions` | 2081 | 19 | - | 3 | - |
| 2 | `OnPlaybackStopped` | 1064 | 18 | - | 3 | 2 |
| 3 | `SendPlayCommand` | 1355 | 15 | - | 4 | 3 |
| 4 | `UpdateNowPlayingItem` | 389 | 14 | 4 | - | 2 |
| 5 | `OnPlaybackProgress` | 903 | 10 | - | 2 | 3 |
| 6 | `UpdatePlaybackSettings` | 1016 | 9 | - | 4 | - |
| 7 | `AuthenticateNewSessionInternal` | 1716 | 9 | - | - | - |
| 8 | `AssertCanControl` | 1575 | - | - | - | 2 |
| 9 | `CreateSessionInfo` | 535 | - | - | - | - |
| 10 | `GetAuthorizationToken` | 1784 | - | - | - | - |
| 11 | `GetProgressItem` | 744 | - | - | - | 3 |
| 12 | `GetSessionInfo` | 494 | - | - | - | - |
| 13 | `LogSessionActivity` | 244 | - | - | - | - |
| 14 | `UpdateLiveStreamActiveSessionMappings` | 871 | - | - | 2 | - |
| 15 | `SessionManager` | 92 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `GetSessions` (line 2081)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 19): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(SessionManager): simplify GetSessions`

### Step 2: `OnPlaybackStopped` (line 1064)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 18): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(SessionManager): simplify OnPlaybackStopped`

### Step 3: `SendPlayCommand` (line 1355)

- **Recipe E (extract function)** - 4 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 3 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 15): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(SessionManager): simplify SendPlayCommand`

### Step 4: `UpdateNowPlayingItem` (line 389)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 14): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(SessionManager): simplify UpdateNowPlayingItem`

### Step 5: `OnPlaybackProgress` (line 903)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 3 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 10): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(SessionManager): simplify OnPlaybackProgress`

### Step 6: `UpdatePlaybackSettings` (line 1016)

- **Recipe E (extract function)** - 4 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 9): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(SessionManager): simplify UpdatePlaybackSettings`

### Step 7: `AuthenticateNewSessionInternal` (line 1716)

- **Recipes G, E, P** - cyclomatic complexity 9; reduce it with the recipes above as they apply.

Commit message: `refactor(SessionManager): simplify AuthenticateNewSessionInternal`

### Step 8: `AssertCanControl` (line 1575)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(SessionManager): simplify AssertCanControl`

### Step 9: `CreateSessionInfo` (line 535)

- *Excess Number of Function Arguments* (7 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(SessionManager): simplify CreateSessionInfo`

### Step 10: `GetAuthorizationToken` (line 1784)

- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(SessionManager): simplify GetAuthorizationToken`

### Step 11: `GetProgressItem` (line 744)

- **Recipe P (named predicate)** - 3 complex conditional expression(s).

Commit message: `refactor(SessionManager): simplify GetProgressItem`

### Step 12: `GetSessionInfo` (line 494)

- *Excess Number of Function Arguments* (6 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(SessionManager): simplify GetSessionInfo`

### Step 13: `LogSessionActivity` (line 244)

- *Excess Number of Function Arguments* (6 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(SessionManager): simplify LogSessionActivity`

### Step 14: `UpdateLiveStreamActiveSessionMappings` (line 871)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.

Commit message: `refactor(SessionManager): simplify UpdateLiveStreamActiveSessionMappings`

### Step 15: `SessionManager` (line 92)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(SessionManager): simplify SessionManager`

### File-level smells

- *Number of Functions in a Single Module*: S (not first)
- *Overall Code Complexity*: follows the functions
- *Primitive Obsession*: PO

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
python tools/refactor_guard.py Emby.Server.Implementations/Session/SessionManager.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py Emby.Server.Implementations/Session/SessionManager.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- Emby.Server.Implementations/Session/SessionManager.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together Emby.Server.Implementations/Session/SessionManager.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-012 (Emby.Server.Implementations/Session/SessionManager.cs)
Baseline score: 4.48
Final score:    <x.xx>
Steps completed: <n> of 15
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## 10. Report (round 7, night run)

```
Task: R7-012 (Emby.Server.Implementations/Session/SessionManager.cs)
Baseline score: 4.48
Final score:    8.15 (no split: both groupings tried were WORSE, see below)
Steps completed: 10 of 15 (steps 1-8, 11, 14). Step 9 and 12 (PO) FLAT; steps 10, 13, 15 have no applicable recipe (frozen signatures, constructor over-injection)
Steps reverted:  4 trials, none committed:
  - GetSessions, Recipe G on the user lookup (if user not null / else return []): FLAT 4.85
  - CreateSessionInfo and GetSessionInfo, Recipe PO with one shared SessionClient struct (forwarded): FLAT 7.66 alone and together (the category stays for LogSessionActivity, GetAuthorizationToken and GetSessions, all frozen)
  - Recipe S, grouping 1 (SessionManager.Playback.cs, 39 playback-reporting members): 8.15 -> 8.41 WORSE, Lines of Code in a Single File appears in the original (it was hidden behind Number of Functions); Playback.cs 9.68 (Primitive Obsession)
  - Recipe S, grouping 2 (Playback.cs plus SessionManager.Commands.cs, 26 remote-control and messaging members): 8.15 -> 8.67 WORSE, String Heavy Function Arguments appears in the original; Commands.cs 10.00. With the SessionClient PO on top (uncommitted, measured only) still 8.67 WORSE on the same smell. Two groupings tried, so the split is blocked under Recipe S.
Smells left without a recipe:
  - Number of Functions in a Single Module: Recipe S blocked (two groupings WORSE, see above)
  - Bumpy Road Ahead, GetSessions (2 bumps): the user-lookup block writes three locals read later and returns [] on one path; the controllable-user block assigns result and returns [] on one path. E, EH and XR exclude a block that both assigns a local read later and returns; G measured FLAT.
  - Excess Number of Function Arguments: LogSessionActivity (6, public, ISessionManager, called from tests), GetAuthorizationToken (5, internal, called from tests), GetSessions (5, public interface member) are frozen; GetSessionInfo (6) and CreateSessionInfo (7) PO FLAT because the frozen ones keep the category
  - Constructor Over-Injection (13): no recipe
  - Primitive Obsession: the frozen string-heavy signatures dominate; the PO group above did not clear it
Recipes used: E, P
Build: PASS (Jellyfin.sln --no-incremental: 0 errors, 211 warnings, as at the start; the one SessionManager warning, CA1721 on Sessions/GetSessions, predates the task)
Tests: Jellyfin.Server.Implementations.Tests 1075 pass, 44 skipped, after every step; Jellyfin.Server.Integration.Tests full run (3 h 9 min, four lanes testing at once, machine swapping): 1004 pass, 3 skipped, 3 fail: Acceptance.RecordingPathAcceptanceTests.RecordingPaths_MatchRecording (empty "airing" line), Acceptance.WebSocketAcceptanceTests.WebSocket_MatchRecording (ScheduledTasksInfo subscription, known flake), Acceptance.AudioNormalizationAcceptanceTests.AudioNormalization_MatchRecording (startup request aborted, timeout). The run also logged one xUnit "Catastrophic failure: ObjectDisposedException ... SessionManager" at 5 min 37 s, attached to no test. Rerun under the machine-wide lock at the final commit: the three failed tests plus every Session*, Playstate* and Playback* integration and acceptance test, 72 of 72 pass, no fatal error. The diff touches no disposal code; the likely source is described under Observations (not reproduced at the start commit: it is a timing race and the machine was locked for serial runs).
Commits: 7ab7aac83e cde1090960 87a36653f0 0173766610 38ff902c32 e7e323538a 63927b00fc b47fe85602 a245f8b08b d1b66801b7 94488e6399 2d155898a2 b9b80b09c8 8d0300ad6d e31e6149cf 39eb0628cf 8260136ca1
Unsure about:
  - GetProgressItem (39eb0628cf): one predicate combines Recipe P's pattern-variable form (libraryVideo = libraryItem as Video) with its out-variable form (mediaSourceItemId = default, then TryParse); each form is in the playbook, their combination in one predicate is not shown there.
  - E step 6 where the flag starts as a literal: "var changed = false; changed = UpdateProgressPosition(..., changed);" (OnPlaybackProgress) and the four stream-index helpers of UpdatePlaybackSettings.
  - E step 8 with a declaration, as in R7-001: "List<BaseItem> items = GetPlayItems(command, user);", "User user = GetRequestedUser(request);", "var playedToCompletion = SaveStoppedUserData(users, libraryItem, info);", and "var result = FilterByDeviceId(Sessions, deviceId);".
  - The GetSessions filters capture their parameters in deferred LINQ lambdas where the original captured locals; none of those locals (isApiKey, user, userId, minActiveDate) is assigned after the filter is built, so the enumeration sees the same values.
  - ThrowIfNegativePositionAsync throws ArgumentOutOfRangeException(nameof(info)) from the helper; its parameter keeps the name info, so the ParamName is unchanged; the exception reaches the caller through the awaited task as before.
  - UpdatePlaybackSettings: the inner-block form was chosen after measuring the whole-if/else form (7.00 UP, helpers kept two bumps each) against it (7.21).
Candidate recipes (not added tonight):
  - Recipe S: allow a third grouping (or the four-file exception) when the only smell a split reveals in the original is one that the split itself unmasked (Lines of Code in a Single File hidden behind Number of Functions; String Heavy Function Arguments when the moved members were the non-string ones). SessionManager: 8.15 -> 8.67 with Playback.cs 9.68 and Commands.cs 10.00.
  - EH/XR combination for a block that assigns a local read later AND returns a constant on one path (GetSessions, both bumps; same finding as R7-026 ProbeVideo).
Observations (behaviour kept as is):
  - OnPlaybackStopped reports PlayedToCompletion from the last user of the session only (the loop overwrites the value per user), now in SaveStoppedUserData.
  - The item-info resolution of the stop path (ResolveStoppedItemAsync) does not copy the media source's RunTimeTicks into the item, unlike UpdateNowPlayingItem (SetNowPlayingItemInfoAsync).
  - GetItemInfo removes ItemFields.People twice (harmless).
  - UserDataChangeNotifier.UpdateTimerCallback (async void, Emby.Server.Implementations/EntryPoints) calls SessionManager.SendMessageToUserSessions without a try/catch; if the debounce timer fires after the SessionManager is disposed (server shutdown, test-host teardown), CheckDisposed throws ObjectDisposedException unhandled. That matches the catastrophic failure logged in the loaded integration run. Not caused by this task; not fixed.
  - R7-012 changes are covered by the SessionManager unit tests only in part (OnPlaybackStart/OnPlaybackStopped per-user overloads, idle playback, authentication argument checks); the rest relies on the integration and acceptance suites.
```
