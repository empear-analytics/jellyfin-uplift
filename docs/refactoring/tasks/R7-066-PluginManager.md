# R7-066 - refactor `Emby.Server.Implementations/Plugins/PluginManager.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **7.55** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 969 lines (449 lines of code) |
| Git churn | 93 commits |
| Lane | `Emby.Server.Implementations` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, SS, XL, XR |
| Smells without a recipe | none |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py Emby.Server.Implementations/Plugins/PluginManager.cs
```

The score must read 7.55. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Overall Code Complexity | 2 | follows the functions |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Large Method | 2 | E, ET, SS |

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
| 1 | `LoadAssemblies` | 106 | 15 | - | 2 | - |
| 2 | `CreatePluginInstance` | 592 | 10 | - | 2 | - |
| 3 | `ReconcileManifest` | 509 | 15 | - | - | - |
| 4 | `DiscoverPlugins` | 793 | 13 | - | - | - |
| 5 | `LoadManifest` | 720 | 9 | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `LoadAssemblies` (line 106)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 15): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(PluginManager): simplify LoadAssemblies`

### Step 2: `CreatePluginInstance` (line 592)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 10): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(PluginManager): simplify CreatePluginInstance`

### Step 3: `ReconcileManifest` (line 509)

- **Recipes G, E, P** - cyclomatic complexity 15; reduce it with the recipes above as they apply.

Commit message: `refactor(PluginManager): simplify ReconcileManifest`

### Step 4: `DiscoverPlugins` (line 793)

- **Recipes G, E, P** - cyclomatic complexity 13; reduce it with the recipes above as they apply.

Commit message: `refactor(PluginManager): simplify DiscoverPlugins`

### Step 5: `LoadManifest` (line 720)

- **Recipes G, E, P** - cyclomatic complexity 9; reduce it with the recipes above as they apply.

Commit message: `refactor(PluginManager): simplify LoadManifest`

### File-level smells

- *Overall Code Complexity*: follows the functions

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
python tools/refactor_guard.py Emby.Server.Implementations/Plugins/PluginManager.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py Emby.Server.Implementations/Plugins/PluginManager.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- Emby.Server.Implementations/Plugins/PluginManager.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together Emby.Server.Implementations/Plugins/PluginManager.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-066 (Emby.Server.Implementations/Plugins/PluginManager.cs)
Baseline score: 7.55
Final score:    <x.xx>
Steps completed: <n> of 5
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## Report (filled in by the agent)

```
Task: R7-066 (Emby.Server.Implementations/Plugins/PluginManager.cs)
Baseline score: 7.55
Final score:    10.00
Steps completed: 5 of 5 (plus MergeLocalManifest, a helper that became Complex Method cc 10)
Steps reverted:  1 (MergeLocalManifest body split out whole: FLAT 9.68; a split into two helpers then scored 10.00)
Smells left without a recipe: NONE
Build: PASS (Emby.Server.Implementations project build, 0 new warnings; Jellyfin.sln not rebuilt by this agent)
Tests: PASS (Jellyfin.Server.Implementations.Tests 1102 passed; acceptance classes Plugin, PackageCatalog, Package all pass; full integration suite not run, as instructed)
Commits: 9, 8 refactor and 1 report (git log --oneline campaign/round7..HEAD)
Unsure about: Jellyfin.sln full build and the full integration suite were not run (fast loop only).
```

Recipes used: E (six commits), XR (Skipped form, LoadAssemblies). Scores per step: 7.55, 7.80, 8.24, 8.36, 8.45, 8.67, 8.89, 9.68, 10.00.
Remaining smells: none. Frozen-API smells: none present.
Candidate new recipes: a Recipe P analogue for non-boolean `string.IsNullOrEmpty(a) ? b : a` merges (MergeLocalManifest), not needed after the E split.
