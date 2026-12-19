# R7-047 - refactor `MediaBrowser.Providers/Manager/ProviderManager.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **6.84** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 1371 lines (697 lines of code) |
| Git churn | 316 commits |
| Lane | `MediaBrowser.Providers` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | Constructor Over-Injection |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py MediaBrowser.Providers/Manager/ProviderManager.cs
```

The score must read 6.84. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Deep, Nested Complexity | 3 | G, CI, CX, XR, EH |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Complex Conditional | 2 | P |
| Large Method | 2 | E, ET, SS |
| Excess Number of Function Arguments | 2 | CX, PO (a non-private signature only as Recipe PO allows) |
| Constructor Over-Injection | 2 | none - report it |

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
| 1 | `GetRemoteSearchResults` | 934 | 12 | 4 | 2 | - |
| 2 | `IsSaverEnabledForItem` | 862 | 11 | 5 | 3 | - |
| 3 | `CanRefreshMetadata` | 571 | 13 | - | - | 2 |
| 4 | `StartProcessingRefreshQueue` | 1165 | 13 | - | - | 2 |
| 5 | `CanRefreshImages` | 413 | 9 | - | - | - |
| 6 | `SaveMetadataAsync` | 802 | 9 | - | - | - |
| 7 | `AddParts` | 153 | - | - | - | - |
| 8 | `GetImageProvidersInternal` | 403 | - | - | - | - |
| 9 | `GetImages` | 336 | - | - | - | - |
| 10 | `GetMetadataProvidersInternal` | 498 | - | - | - | - |
| 11 | `GetOrCreateOrderedProviders` | 508 | - | - | - | - |
| 12 | `OnRefreshProgress` | 1116 | - | - | - | 2 |
| 13 | `SaveImage` | 190 | - | - | - | - |
| 14 | `ProviderManager` | 110 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `GetRemoteSearchResults` (line 934)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 12): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(ProviderManager): simplify GetRemoteSearchResults`

### Step 2: `IsSaverEnabledForItem` (line 862)

- **Recipe G (guard clauses)** - nesting is 5, target is under 4.
- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 11): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ProviderManager): simplify IsSaverEnabledForItem`

### Step 3: `CanRefreshMetadata` (line 571)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 13): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ProviderManager): simplify CanRefreshMetadata`

### Step 4: `StartProcessingRefreshQueue` (line 1165)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 13): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(ProviderManager): simplify StartProcessingRefreshQueue`

### Step 5: `CanRefreshImages` (line 413)

- **Recipes G, E, P** - cyclomatic complexity 9; reduce it with the recipes above as they apply.
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ProviderManager): simplify CanRefreshImages`

### Step 6: `SaveMetadataAsync` (line 802)

- **Recipes G, E, P** - cyclomatic complexity 9; reduce it with the recipes above as they apply.

Commit message: `refactor(ProviderManager): simplify SaveMetadataAsync`

### Step 7: `AddParts` (line 153)

- *Excess Number of Function Arguments* (6 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ProviderManager): simplify AddParts`

### Step 8: `GetImageProvidersInternal` (line 403)

- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ProviderManager): simplify GetImageProvidersInternal`

### Step 9: `GetImages` (line 336)

- *Excess Number of Function Arguments* (6 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ProviderManager): simplify GetImages`

### Step 10: `GetMetadataProvidersInternal` (line 498)

- *Excess Number of Function Arguments* (6 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ProviderManager): simplify GetMetadataProvidersInternal`

### Step 11: `GetOrCreateOrderedProviders` (line 508)

- *Excess Number of Function Arguments* (6 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ProviderManager): simplify GetOrCreateOrderedProviders`

### Step 12: `OnRefreshProgress` (line 1116)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(ProviderManager): simplify OnRefreshProgress`

### Step 13: `SaveImage` (line 190)

- *Excess Number of Function Arguments* (7 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ProviderManager): simplify SaveImage`

### Step 14: `ProviderManager` (line 110)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(ProviderManager): simplify ProviderManager`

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
python tools/refactor_guard.py MediaBrowser.Providers/Manager/ProviderManager.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.Providers/Manager/ProviderManager.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.Providers/Manager/ProviderManager.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together MediaBrowser.Providers/Manager/ProviderManager.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-047 (MediaBrowser.Providers/Manager/ProviderManager.cs)
Baseline score: 6.84
Final score:    <x.xx>
Steps completed: <n> of 14
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## 10. Report (round 7, night run)

```
Task: R7-047 (MediaBrowser.Providers/Manager/ProviderManager.cs)
Baseline score: 6.84 (the file changed since c38993adb6 only by 7935e275c0, R7-023, two SaveImage call sites; 6.84 measured at both, taken as the baseline)
Final score:    9.68 (ProviderManager.cs); ProviderManager.RefreshQueue.cs 10.00; ProviderManager.Parts.cs 9.68
Steps completed: 11 of 14 (steps 7 AddParts and 13 SaveImage: public IProviderManager members, signatures frozen; step 14 constructor over-injection, no recipe)
Steps reverted:  Recipe G on includeDisabled in IsSaverEnabledForItem (FLAT 7.91; EH step 7 cleared the bumps instead); ET on CanRefreshImages and P on OnRefreshProgress before the first split (DOWN 8.64 -> 8.28 and 8.38: Lines of Code in a Single File; both UP after the split); Recipe PO on each private method alone (FLAT, before and after the second split: the frozen public methods keep Excess Number of Function Arguments in the file)
Smells left without a recipe: Constructor Over-Injection (ProviderManager.cs, 13 arguments); Excess Number of Function Arguments on AddParts (6) and three SaveImage overloads (5, 6, 7) in ProviderManager.Parts.cs (IProviderManager members, Jellyfin.Controller package: frozen)
Recipes used: E, E, EH, EH, P, ET, P, CI, S, P, D, ET, CI, S, PO (group)
Build: PASS (Jellyfin.sln --no-incremental, 0 errors, 211 warnings = base; none in the three files)
Tests: PASS (Jellyfin.Providers.Tests 513/513 after every step; Jellyfin.Server.Integration.Tests 1006 pass, 3 skipped, 1 failed: WebSocketAcceptanceTests.WebSocket_MatchRecording, known flaky, passed alone at the final commit)
Commits: f3d5d916f9 768905c680 53c41f6cad 40042ab1b2 485f7964fc b174ff7864 efdc9c6d3d 908303fe94 8825eceab7 7858e3a156 7062c2de06 831884ce77 72b6f61fb9 05b12ffca0 b0ba45ba23
Unsure about: (1) The second split (05b12ffca0) moves AddParts with the four SaveImage overloads: their only common trait is a frozen signature with Excess Number of Function Arguments, so the theme is weak (CodeScene reports no Low Cohesion). It is FLAT alone and was kept under Recipe S's "FLAT split that enables a step"; the step it enables is a rule-1 group of Recipe PO over seven private methods (each alone FLAT, measured after the split; the group alone without the split FLAT too; split + group UP, 9.38 -> 9.68). The playbook does not say whether the enabled step may itself be such a group. (2) The first split (8825eceab7) revealed Code Duplication in the new file (OnRefreshStart / OnRefreshComplete, not reported in the large file); Recipe D (two values: the event and its nameof) cleared it in the next commit. (3) Recipe D there passes the event's delegate as an argument; it is read at the call, where the copy read it, with nothing in between. (4) The first integration run was aborted by me after 37 minutes: I took the idle dotnet exec parent for a hung test host. The rerun took 42 minutes under load from the other lanes and is the result given above.
Candidate recipes: Recipe S amendment: say whether a FLAT split may enable a rule-1 group (one recipe over several methods) rather than a single step (ProviderManager, second split + PO group). Recipe PO note: Excess Number of Function Arguments is scored per file, so a single PO step is FLAT while any other method (here frozen ones) keeps the smell; moving the frozen methods to their own file is what lets the private ones clear it.
```
