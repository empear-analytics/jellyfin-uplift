# R7-116 - refactor `MediaBrowser.Controller/Entities/TV/Series.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **8.56** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 574 lines (276 lines of code) |
| Git churn | 199 commits |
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
python tools/codehealth_check.py MediaBrowser.Controller/Entities/TV/Series.cs
```

The score must read 8.56. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Complex Conditional | 2 | P |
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
| 1 | `RefreshAllMetadataInternal` | 347 | 16 | - | 3 | - |
| 2 | `FilterEpisodesBySeason` | 479 | 11 | - | - | 4 |
| 3 | `GetSeasonEpisodes` | 458 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `RefreshAllMetadataInternal` (line 347)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 16): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(Series): simplify RefreshAllMetadataInternal`

### Step 2: `FilterEpisodesBySeason` (line 479)

- **Recipe P (named predicate)** - 4 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 11): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(Series): simplify FilterEpisodesBySeason`

### Step 3: `GetSeasonEpisodes` (line 458)

- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(Series): simplify GetSeasonEpisodes`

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
python tools/refactor_guard.py MediaBrowser.Controller/Entities/TV/Series.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.Controller/Entities/TV/Series.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.Controller/Entities/TV/Series.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together MediaBrowser.Controller/Entities/TV/Series.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-116 (MediaBrowser.Controller/Entities/TV/Series.cs)
Baseline score: 8.56
Final score:    <x.xx>
Steps completed: <n> of 3
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## Report (filled in by the agent, 2026-12-18)

```
Task: R7-116 (MediaBrowser.Controller/Entities/TV/Series.cs)
Baseline score: 8.56
Final score:    9.68
Steps completed: 2 of 3 (step 3 not possible: frozen public signature)
Steps reverted:  progress-report dedup (Recipe D) alone and on top of the item-refresh helper: FLAT (8.67);
                 loops extracted without the item-refresh helper: FLAT (8.67, Bumpy Road remained)
Smells left without a recipe: NONE
Build: PASS (Controller project per step; Integration.Tests project built, 0 errors)
Tests: PASS (Jellyfin.Controller.Tests 1411/1411 per step; acceptance classes LibraryScan 3/3, SubtitleSkips 1/1; full integration suite not run, as instructed)
Commits: 3 (P on RefreshAllMetadataInternal 8.56->8.67; E+CX on RefreshAllMetadataInternal 8.67->8.81; P x2 on FilterEpisodesBySeason 8.81->9.68), plus this report commit
Remaining smell: Excess Number of Function Arguments, public GetSeasonEpisodes (5 parameters): public signature frozen, plugin package.
Recipes used: P, E, CX. No new recipes; candidates: none.
Unsure about: the second loop's returned numComplete is assigned and never read (kept to keep both helpers identical in shape; no warning raised).
```
