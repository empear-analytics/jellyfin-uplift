# R7-088 - refactor `Jellyfin.Api/Controllers/SyncPlayController.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **8.03** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 440 lines (231 lines of code) |
| Git churn | 29 commits |
| Lane | `Jellyfin.Api` |
| Recipes needed | D |
| Smells without a recipe | none |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py Jellyfin.Api/Controllers/SyncPlayController.cs
```

The score must read 8.03. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Code Duplication | 2 | D |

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
| 1 | `SyncPlayBuffering` | 298 | - | - | - | - |
| 2 | `SyncPlayJoinGroup` | 73 | - | - | - | - |
| 3 | `SyncPlayMovePlaylistItem` | 196 | - | - | - | - |
| 4 | `SyncPlayNextItem` | 360 | - | - | - | - |
| 5 | `SyncPlayPreviousItem` | 378 | - | - | - | - |
| 6 | `SyncPlayQueue` | 214 | - | - | - | - |
| 7 | `SyncPlayReady` | 320 | - | - | - | - |
| 8 | `SyncPlayRemoveFromPlaylist` | 178 | - | - | - | - |
| 9 | `SyncPlaySeek` | 280 | - | - | - | - |
| 10 | `SyncPlaySetIgnoreWait` | 342 | - | - | - | - |
| 11 | `SyncPlaySetNewQueue` | 139 | - | - | - | - |
| 12 | `SyncPlaySetPlaylistItem` | 160 | - | - | - | - |
| 13 | `SyncPlaySetRepeatMode` | 396 | - | - | - | - |
| 14 | `SyncPlaySetShuffleMode` | 414 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `SyncPlayBuffering` (line 298)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SyncPlayController): simplify SyncPlayBuffering`

### Step 2: `SyncPlayJoinGroup` (line 73)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SyncPlayController): simplify SyncPlayJoinGroup`

### Step 3: `SyncPlayMovePlaylistItem` (line 196)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SyncPlayController): simplify SyncPlayMovePlaylistItem`

### Step 4: `SyncPlayNextItem` (line 360)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SyncPlayController): simplify SyncPlayNextItem`

### Step 5: `SyncPlayPreviousItem` (line 378)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SyncPlayController): simplify SyncPlayPreviousItem`

### Step 6: `SyncPlayQueue` (line 214)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SyncPlayController): simplify SyncPlayQueue`

### Step 7: `SyncPlayReady` (line 320)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SyncPlayController): simplify SyncPlayReady`

### Step 8: `SyncPlayRemoveFromPlaylist` (line 178)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SyncPlayController): simplify SyncPlayRemoveFromPlaylist`

### Step 9: `SyncPlaySeek` (line 280)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SyncPlayController): simplify SyncPlaySeek`

### Step 10: `SyncPlaySetIgnoreWait` (line 342)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SyncPlayController): simplify SyncPlaySetIgnoreWait`

### Step 11: `SyncPlaySetNewQueue` (line 139)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SyncPlayController): simplify SyncPlaySetNewQueue`

### Step 12: `SyncPlaySetPlaylistItem` (line 160)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SyncPlayController): simplify SyncPlaySetPlaylistItem`

### Step 13: `SyncPlaySetRepeatMode` (line 396)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SyncPlayController): simplify SyncPlaySetRepeatMode`

### Step 14: `SyncPlaySetShuffleMode` (line 414)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SyncPlayController): simplify SyncPlaySetShuffleMode`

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
python tools/refactor_guard.py Jellyfin.Api/Controllers/SyncPlayController.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py Jellyfin.Api/Controllers/SyncPlayController.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- Jellyfin.Api/Controllers/SyncPlayController.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --dedup --together Jellyfin.Api/Controllers/SyncPlayController.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-088 (Jellyfin.Api/Controllers/SyncPlayController.cs)
Baseline score: 8.03
Final score:    <x.xx>
Steps completed: <n> of 14
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```
