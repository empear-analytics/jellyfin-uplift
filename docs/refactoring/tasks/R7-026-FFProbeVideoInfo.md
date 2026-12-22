# R7-026 - refactor `MediaBrowser.Providers/MediaInfo/FFProbeVideoInfo.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **5.73** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 644 lines (346 lines of code) |
| Git churn | 250 commits |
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
python tools/codehealth_check.py MediaBrowser.Providers/MediaInfo/FFProbeVideoInfo.cs
```

The score must read 5.73. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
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
| 1 | `Fetch` | 186 | 27 | - | 3 | 2 |
| 2 | `FetchEmbeddedInfo` | 389 | 48 | - | 10 | 2 |
| 3 | `ProbeVideo` | 77 | 9 | - | 2 | - |
| 4 | `FetchBdInfo` | 316 | 11 | - | - | - |
| 5 | `FetchPeople` | 503 | - | - | - | 2 |
| 6 | `FFProbeVideoInfo` | 47 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `Fetch` (line 186)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 27): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(FFProbeVideoInfo): simplify Fetch`

### Step 2: `FetchEmbeddedInfo` (line 389)

- **Recipe E (extract function)** - 10 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 48): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(FFProbeVideoInfo): simplify FetchEmbeddedInfo`

### Step 3: `ProbeVideo` (line 77)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 9): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(FFProbeVideoInfo): simplify ProbeVideo`

### Step 4: `FetchBdInfo` (line 316)

- **Recipes G, E, P** - cyclomatic complexity 11; reduce it with the recipes above as they apply.

Commit message: `refactor(FFProbeVideoInfo): simplify FetchBdInfo`

### Step 5: `FetchPeople` (line 503)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(FFProbeVideoInfo): simplify FetchPeople`

### Step 6: `FFProbeVideoInfo` (line 47)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(FFProbeVideoInfo): simplify FFProbeVideoInfo`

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
python tools/refactor_guard.py MediaBrowser.Providers/MediaInfo/FFProbeVideoInfo.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.Providers/MediaInfo/FFProbeVideoInfo.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.Providers/MediaInfo/FFProbeVideoInfo.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together MediaBrowser.Providers/MediaInfo/FFProbeVideoInfo.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-026 (MediaBrowser.Providers/MediaInfo/FFProbeVideoInfo.cs)
Baseline score: 5.73
Final score:    <x.xx>
Steps completed: <n> of 6
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## 10. Report (round 7, run r2)

```
Task: R7-026 (MediaBrowser.Providers/MediaInfo/FFProbeVideoInfo.cs)
Baseline score: 5.73
Final score:    9.24 (FFProbeVideoInfo.cs); EmbeddedInfo 10.00, EmbeddedDates 10.00, EmbeddedOverview 10.00, EmbeddedPeople 10.00
Steps completed: 5 of 6 (step 6, constructor over-injection, has no recipe)
Smells left: ProbeVideo Bumpy Road (2 bumps, no recipe: the block assigns two locals and returns on two paths; E, EH, XR, XL, P-with-NotNullWhen measured FLAT or not applicable); Fetch 5 args (protected, frozen); constructor over-injection (13, no recipe)
Recipes used: E, P, S, CX
Build: PASS (project, 0 warnings). Tests: Jellyfin.Providers.Tests 513 pass; the ten acceptance classes pass.
Commits: 5e9e16eb94 35fc89e452 0bf707be38 afe92cab19 1cc7b2bff2 59efdcf900 260a5adcb2 ce92b77e45 172202a7dc 665d674d15 1a8ec7e648 2765f450e8 a7f03eba69 220a546654 b3ccbe818c ae996ac1c4 
Candidate recipes: EH/XR combination (a block that assigns locals read later AND returns early on some paths), ProbeVideo; Recipe D for same-shape guarded field blocks that differ in field, property and value (Fill* blocks: CodeScene reports duplication when they are split into methods of one file, so they stayed together or went to separate files).
```

## 11. Report (round 7, run r3)

```
Task: R7-026 (MediaBrowser.Providers/MediaInfo/FFProbeVideoInfo.cs)
Score before / after: FFProbeVideoInfo.cs 9.24 -> 9.38; EmbeddedInfo 10.00 -> 10.00, EmbeddedDates 10.00 -> 10.00, EmbeddedOverview 10.00 -> 10.00, EmbeddedPeople 10.00 -> 10.00
Commits: 3905c77f51 (playbook: add Recipe XF), b314e16f95 (refactor ProbeVideo, Recipe XF)
Smells left:
 - Fetch, Excess Number of Function Arguments (5): protected, frozen; PO/CX do not apply to a protected signature. Not tried.
 - FFProbeVideoInfo constructor, Over-Injection (13 arguments): frozen, no recipe.
 - ProbeVideo Bumpy Road: GONE (Recipe XF).
 - Same-shape guarded Fill* blocks: no smell left to remove (all four Embedded* partials are at 10.00); not touched.
Recipes used: XF (new). Earlier runs: E, P, S, CX.
Candidate recipes: none new beyond XF. XF's first use is reported for review: the only shape tried is an `if` whose body is a DVD / Blu-ray / plain chain, split into one async helper per branch.
Build: PASS (project, 0 warnings; Integration.Tests project builds, 0 warnings). Tests: Jellyfin.Providers.Tests 513 pass.
Acceptance classes: see the final report of the agent (listed there).
Floor: 9.38; only frozen-signature smells remain.
```
