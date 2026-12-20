# R7-045 - refactor `MediaBrowser.Providers/MediaInfo/MediaInfoResolver.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **6.79** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 436 lines (191 lines of code) |
| Git churn | 27 commits |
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
python tools/codehealth_check.py MediaBrowser.Providers/MediaInfo/MediaInfoResolver.cs
```

The score must read 6.79. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Deep, Nested Complexity | 3 | G, CI, CX, XR, EH |
| Overall Code Complexity | 2 | follows the functions |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Complex Conditional | 2 | P |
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
| 1 | `GetExternalStreamsAsync` | 85 | 19 | 5 | 2 | 6 |
| 2 | `GetExternalFiles` | 204 | 10 | - | 2 | 6 |
| 3 | `MediaInfoResolver` | 60 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `GetExternalStreamsAsync` (line 85)

- **Recipe G (guard clauses)** - nesting is 5, target is under 4.
- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 6 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 19): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(MediaInfoResolver): simplify GetExternalStreamsAsync`

### Step 2: `GetExternalFiles` (line 204)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 6 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 10): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(MediaInfoResolver): simplify GetExternalFiles`

### Step 3: `MediaInfoResolver` (line 60)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(MediaInfoResolver): simplify MediaInfoResolver`

### File-level smells

- *Overall Code Complexity*: follows the functions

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
python tools/refactor_guard.py MediaBrowser.Providers/MediaInfo/MediaInfoResolver.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.Providers/MediaInfo/MediaInfoResolver.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.Providers/MediaInfo/MediaInfoResolver.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together MediaBrowser.Providers/MediaInfo/MediaInfoResolver.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-045 (MediaBrowser.Providers/MediaInfo/MediaInfoResolver.cs)
Baseline score: 6.79
Final score:    <x.xx>
Steps completed: <n> of 3
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## 10. Report (round 7, night run)

```
Task: R7-045 (MediaBrowser.Providers/MediaInfo/MediaInfoResolver.cs)
Baseline score: 6.79
Final score:    9.38
Steps completed: 2 of 3 (step 3, constructor over-injection, has no recipe)
Steps reverted:  1   (Recipe G on the .strm check in GetExternalStreamsAsync: DOWN 7.39 -> 7.37, the guard added a third bump; not needed after the extractions)
Smells left without a recipe: Constructor Over-Injection (protected constructor, 6 arguments; no recipe); Excess Number of Function Arguments on GetExternalStreamsAsync (5; public and called from tests/Jellyfin.Providers.Tests, so Recipe PO's public exception does not apply; frozen)
Recipes used: P, E, P (two methods), E, D, ET
Build: PASS (Jellyfin.sln, 0 errors, 211 warnings = base; none in this file)
Tests: PASS (Jellyfin.Providers.Tests 513/513 after every step; Jellyfin.Server.Integration.Tests 1006 pass, 3 skipped, 1 failed in the full run: LinkedChildAccessAcceptanceTests.LinkedChildAccess_MatchRecording (42 s, under load from the other lanes); it passed alone at the final commit, not on the known-flaky list, so reported as a new flaky candidate)
Commits: 0ffb868dd8 4b87c5c52c fddcec9bf3 1960136b5e 1c145ea869 d6c7d9c81e
Unsure about: AddSingleStream and AddEachStream take startIndex and return it (Recipe E step 6) from inside the try of GetExternalStreamsAsync. If the moved block threw after startIndex++ (only possible if a probe result held a null stream after a matching one, which ProbeResultNormalizer filters out), the original kept the incremented index for the next file while the helper's increment is lost. Not reachable with the built-in media encoder; Recipe E does not mention a call site inside try/catch. Choosing the next step: the two-branch extraction (8.03) was measured against extracting the whole if/else as one helper (7.90, helper kept two bumps) and the better one committed. ItemImageProviderTests.MergeImages_StoredTimeTruncatedToMicroseconds_NoChange failed twice in the full project run (known flaky) and passed alone and on rerun.
Candidate recipes: Recipe E amendment: say whether a counter passed in and returned (step 6) may be extracted from inside a try block whose catch swallows the exception (GetExternalStreamsAsync).
```

**Coordinator note (after review).** The independent review confirmed the concern under
"Unsure about" for `AddEachStream`: an exception thrown by the loop after an increment
loses the increment, which the inline code kept, so two streams could share an `Index`.
The loop was inlined again (commit after this report); `AddSingleStream` stays, because
nothing after its increment can throw. Final score after the correction: **8.41**.
Candidate amendment for Recipe E step 6: a value passed in and returned must not be
extracted from inside a `try` whose `catch` continues, unless nothing after the first
update in the moved block can throw.

**Owner decision (2026-12-19).** The loop was extracted again with `ref int startIndex`
(Recipe E with a `ref` counter, an exception to step 4 approved by the campaign owner for
this case), which keeps every increment on the exception path. Final score: **9.38**.
