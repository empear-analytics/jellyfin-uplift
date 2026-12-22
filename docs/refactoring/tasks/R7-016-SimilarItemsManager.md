# R7-016 - refactor `Emby.Server.Implementations/Library/SimilarItems/SimilarItemsManager.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **4.94** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 749 lines (455 lines of code) |
| Git churn | 9 commits |
| Lane | `Emby.Server.Implementations` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | Constructor Over-Injection |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py Emby.Server.Implementations/Library/SimilarItems/SimilarItemsManager.cs
```

The score must read 4.94. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Brain Method | 3 | G, E, P |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Deep, Nested Complexity | 3 | G, CI, CX, XR, EH |
| Overall Code Complexity | 2 | follows the functions |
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
| 1 | `ResolveRemoteReferences` | 534 | 18 | 4 | 3 | 2 |
| 2 | `GetSimilarItemsAsync` | 92 | - | 5 | 4 | - |
| 3 | `GetMovieRecommendationsAsync` | 306 | - | 4 | - | - |
| 4 | `GetSimilarItemsRecommendationsAsync` | 427 | 11 | - | 2 | - |
| 5 | `GetPersonRecommendations` | 482 | - | - | - | - |
| 6 | `SimilarItemsManager` | 56 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `ResolveRemoteReferences` (line 534)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 18): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (7 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(SimilarItemsManager): simplify ResolveRemoteReferences`

### Step 2: `GetSimilarItemsAsync` (line 92)

- **Recipe G (guard clauses)** - nesting is 5, target is under 4.
- **Recipe E (extract function)** - 4 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity None): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (7 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(SimilarItemsManager): simplify GetSimilarItemsAsync`

### Step 3: `GetMovieRecommendationsAsync` (line 306)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Then, while Complex Method remains** (cyclomatic complexity None): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (6 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(SimilarItemsManager): simplify GetMovieRecommendationsAsync`

### Step 4: `GetSimilarItemsRecommendationsAsync` (line 427)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 11): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(SimilarItemsManager): simplify GetSimilarItemsRecommendationsAsync`

### Step 5: `GetPersonRecommendations` (line 482)

- *Excess Number of Function Arguments* (6 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(SimilarItemsManager): simplify GetPersonRecommendations`

### Step 6: `SimilarItemsManager` (line 56)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(SimilarItemsManager): simplify SimilarItemsManager`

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
python tools/refactor_guard.py Emby.Server.Implementations/Library/SimilarItems/SimilarItemsManager.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py Emby.Server.Implementations/Library/SimilarItems/SimilarItemsManager.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- Emby.Server.Implementations/Library/SimilarItems/SimilarItemsManager.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together Emby.Server.Implementations/Library/SimilarItems/SimilarItemsManager.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-016 (Emby.Server.Implementations/Library/SimilarItems/SimilarItemsManager.cs)
Baseline score: 4.94
Final score:    <x.xx>
Steps completed: <n> of 6
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## 10. Report (round 7, night run)

```
Task: R7-016 (Emby.Server.Implementations/Library/SimilarItems/SimilarItemsManager.cs)
Baseline score: 4.94
Final score:    9.38
Steps completed: 4 of 6 (steps 1-4; step 5 measured FLAT; step 6, constructor over-injection, has no recipe)
Steps reverted:  4   (G on ResolveRemoteReferences: WORSE, cc 18 -> 19; G on GetMovieRecommendationsAsync before the extractions: WORSE, Large Method 100 -> 101 lines, applied later once the method was 66 lines; PO on ResolveRemoteReferences alone: FLAT; PO on ResolveRemoteReferences and GetPersonRecommendations together: FLAT)
Smells left without a recipe: Excess Number of Function Arguments on GetSimilarItemsAsync (7) and GetMovieRecommendationsAsync (6), both ISimilarItemsManager members from MediaBrowser.Controller (frozen; Recipe PO's public exception does not apply); Constructor Over-Injection (7). The private ResolveRemoteReferences (7) and GetPersonRecommendations (6) have a PO step, but it is FLAT, alone and together, while the two frozen methods keep the category, so it was not committed.
Recipes used: P, E, CX, CI, D, G, ET, XR
Build: PASS (Jellyfin.sln --no-incremental: 0 errors, 211 warnings, none in this file)
Tests: PASS (Jellyfin.Server.Implementations.Tests 1075 pass, 44 skipped, after every step; the covering acceptance suites RemoteSimilar, SimilarItemsGaps, Recommendation, ControllerRead, MusicVideo, AutoCollection and BookMetadata, 129 tests, pass after step 2; Jellyfin.Server.Integration.Tests at the end: 1006 pass, 3 skipped, 1 fail, WebSocketAcceptanceTests.WebSocket_MatchRecording, the known flaky test, which passes when rerun alone)
Commits: e4183fe3b2 f264633bcf 55decad8a9 823ad2abcd 117c476b50 abaed7e42a 70992ef0c3 2dcb7e0655 1391f4ba74 81724fc02c 60dae165a0 e9d88920e5 6faa3a4e57 7adad6e5b3
Unsure about: (1) 117c476b50 built its CX struct RemoteProviderCall (provider, remoteProvider, providerOrder, cachePath) inside the provider loop, once per iteration, directly before the block; CX says "constructed once", which this reads as once per execution of the block (no member is assigned after the construction). The next commit (abaed7e42a, CI) moved that construction into AddProviderResultsAsync, outside any loop. (2) abaed7e42a (CI) passes the existing SimilarSearchContext under its own name, searchContext, so the moved call AddLocalProviderResultsAsync(localProvider, providerOrder, searchContext) is unchanged; the other reads became searchContext.X. (3) 60dae165a0 (D): the two baseline caps are identical apart from the list passed in (no differing value), so the helper takes only that list and categoryLimit.
Candidate recipes (not added tonight): none needed for this file. Observation for the owner: CodeScene counted the exact complement !(A && B) of Recipe G as one more branch (ResolveRemoteReferences cc 18 -> 19), so G on an && condition inside a Complex Method scores WORSE.
```
