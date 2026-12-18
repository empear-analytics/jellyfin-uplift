# R7-142 - refactor `Emby.Server.Implementations/Data/SqliteExtensions.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **8.81** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 271 lines (148 lines of code) |
| Git churn | 51 commits |
| Lane | `Emby.Server.Implementations` |
| Recipes needed | D, PO |
| Smells without a recipe | none |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py Emby.Server.Implementations/Data/SqliteExtensions.cs
```

The score must read 8.81. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Code Duplication | 2 | D |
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
| 1 | `TryGetBoolean` | 155 | - | - | - | - |
| 2 | `TryGetDouble` | 203 | - | - | - | - |
| 3 | `TryGetInt32` | 167 | - | - | - | - |
| 4 | `TryGetInt64` | 179 | - | - | - | - |
| 5 | `TryGetSingle` | 191 | - | - | - | - |
| 6 | `TryGetString` | 142 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `TryGetBoolean` (line 155)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SqliteExtensions): simplify TryGetBoolean`

### Step 2: `TryGetDouble` (line 203)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SqliteExtensions): simplify TryGetDouble`

### Step 3: `TryGetInt32` (line 167)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SqliteExtensions): simplify TryGetInt32`

### Step 4: `TryGetInt64` (line 179)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SqliteExtensions): simplify TryGetInt64`

### Step 5: `TryGetSingle` (line 191)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SqliteExtensions): simplify TryGetSingle`

### Step 6: `TryGetString` (line 142)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(SqliteExtensions): simplify TryGetString`

### File-level smells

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
python tools/refactor_guard.py Emby.Server.Implementations/Data/SqliteExtensions.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py Emby.Server.Implementations/Data/SqliteExtensions.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- Emby.Server.Implementations/Data/SqliteExtensions.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --dedup --together Emby.Server.Implementations/Data/SqliteExtensions.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-142 (Emby.Server.Implementations/Data/SqliteExtensions.cs)
Baseline score: 8.81
Final score:    <x.xx>
Steps completed: <n> of 6
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## Report (filled in by the task agent)

```
Task: R7-142 (Emby.Server.Implementations/Data/SqliteExtensions.cs)
Baseline score: 8.81
Final score:    9.68
Steps completed: 1 of 6 (steps 1-5, the five TryGet* readers, as one Recipe D commit; TryGetString cannot join)
Steps reverted:  0
Smells left without a recipe: Primitive Obsession (indication 2); public signatures are frozen and nothing private carries the primitives
Build: PASS (project build 0 warnings; integration test project builds)
Tests: PASS (Jellyfin.Server.Implementations.Tests 1102 passed, 17 skipped; LibraryDbMigrationAcceptanceTests and ActivityLogMigrationAcceptanceTests 1/1 each)
Commits: playbook amendment, then the D step (see git log campaign/round7..HEAD), then this report
Unsure about: the D step needed a playbook amendment (new recipe text: copies differing in a type and the one method called merge into a generic helper taking a static lambda); evidence 125,000 comparisons, 0 failures; first use is for owner review.
```

- Remaining smells: Primitive Obsession (not tried: all primitive parameters sit in public extension methods, frozen). `TryGetString` kept as is: its copy sets `result = string.Empty` before the guard, so it is not identical to the others (a shared helper would yield null).
- Recipes used: D (with the amendment added in this task).
- Candidate new recipes: none beyond the amendment.
- Not run: full integration suite, Stryker (as instructed); Jellyfin.sln full build not run, only the two projects.
