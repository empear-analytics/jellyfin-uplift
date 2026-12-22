# R7-070 - refactor `Jellyfin.Api/Controllers/LiveTvController.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **7.78** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 1162 lines (610 lines of code) |
| Git churn | 95 commits |
| Lane | `Jellyfin.Api` |
| Recipes needed | CI, CX, E, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | Constructor Over-Injection, Low Cohesion |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py Jellyfin.Api/Controllers/LiveTvController.cs
```

The score must read 7.78. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Low Cohesion | 3 | none - report it |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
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
| 1 | `GetPrograms` | 628 | 11 | - | - | - |
| 2 | `GetLiveTvChannels` | 140 | - | - | - | - |
| 3 | `GetLiveTvPrograms` | 544 | - | - | - | - |
| 4 | `GetRecommendedPrograms` | 696 | - | - | - | - |
| 5 | `GetRecordings` | 267 | - | - | - | - |
| 6 | `GetRecordingsSeries` | 340 | - | - | - | - |
| 7 | `LiveTvController` | 69 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `GetPrograms` (line 628)

- **Recipes G, E, P** - cyclomatic complexity 11; reduce it with the recipes above as they apply.

Commit message: `refactor(LiveTvController): simplify GetPrograms`

### Step 2: `GetLiveTvChannels` (line 140)

- *Excess Number of Function Arguments* (21 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(LiveTvController): simplify GetLiveTvChannels`

### Step 3: `GetLiveTvPrograms` (line 544)

- *Excess Number of Function Arguments* (27 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(LiveTvController): simplify GetLiveTvPrograms`

### Step 4: `GetRecommendedPrograms` (line 696)

- *Excess Number of Function Arguments* (17 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(LiveTvController): simplify GetRecommendedPrograms`

### Step 5: `GetRecordings` (line 267)

- *Excess Number of Function Arguments* (19 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(LiveTvController): simplify GetRecordings`

### Step 6: `GetRecordingsSeries` (line 340)

- *Excess Number of Function Arguments* (14 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(LiveTvController): simplify GetRecordingsSeries`

### Step 7: `LiveTvController` (line 69)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(LiveTvController): simplify LiveTvController`

### File-level smells

- *Low Cohesion*: no recipe in the playbook. Report it.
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
python tools/refactor_guard.py Jellyfin.Api/Controllers/LiveTvController.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py Jellyfin.Api/Controllers/LiveTvController.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- Jellyfin.Api/Controllers/LiveTvController.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together Jellyfin.Api/Controllers/LiveTvController.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-070 (Jellyfin.Api/Controllers/LiveTvController.cs)
Baseline score: 7.78
Final score:    <x.xx>
Steps completed: <n> of 7
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```
