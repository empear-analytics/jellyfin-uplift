# R7-023 - refactor `MediaBrowser.Providers/Manager/ImageSaver.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **5.60** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 718 lines (315 lines of code) |
| Git churn | 150 commits |
| Lane | `MediaBrowser.Providers` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | none |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py MediaBrowser.Providers/Manager/ImageSaver.cs
```

The score must read 5.60. If it does not, this file changed after the task was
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
| 1 | `GetStandardSavePath` | 396 | 54 | - | 7 | 3 |
| 2 | `SaveImage` | 84 | 35 | - | 3 | 5 |
| 3 | `GetCompatibleSavePaths` | 595 | 19 | - | 3 | - |
| 4 | `GetSavePaths` | 339 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `GetStandardSavePath` (line 396)

- **Recipe E (extract function)** - 7 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 3 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 54): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageSaver): simplify GetStandardSavePath`

### Step 2: `SaveImage` (line 84)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 5 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 35): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (7 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageSaver): simplify SaveImage`

### Step 3: `GetCompatibleSavePaths` (line 595)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 19): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(ImageSaver): simplify GetCompatibleSavePaths`

### Step 4: `GetSavePaths` (line 339)

- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageSaver): simplify GetSavePaths`

### File-level smells

- *Overall Code Complexity*: follows the functions
- *Primitive Obsession*: PO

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
python tools/refactor_guard.py MediaBrowser.Providers/Manager/ImageSaver.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.Providers/Manager/ImageSaver.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.Providers/Manager/ImageSaver.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together MediaBrowser.Providers/Manager/ImageSaver.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-023 (MediaBrowser.Providers/Manager/ImageSaver.cs)
Baseline score: 5.60
Final score:    <x.xx>
Steps completed: <n> of 4
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## 10. Report (round 7, night run)

```
Task: R7-023 (MediaBrowser.Providers/Manager/ImageSaver.cs)
Baseline score: 5.60
Final score:    10.00 (ImageSaver.cs); ProviderManager.cs, changed at two call sites by the last step: 6.84 -> 6.84
Steps completed: 4 of 4, plus the file-level Primitive Obsession group (14 refactor commits)
Steps reverted:  none committed and reverted; measured and not kept: PO of GetSavePaths and GetStandardSavePath
                 alone (FLAT 5.87: the frozen public SaveImage overloads kept Excess Number of Function
                 Arguments; later committed as a pair, see Unsure about); the first shape of the ET chain in
                 GetStandardSavePath, one tail per season block (6.27 but WORSE: the Fanart, Banner and Logo
                 tails brought Code Duplication); reshaped so that the Logo tail keeps the generic naming part
                 (6.18 -> 6.90 UP)
Smells left without a recipe: NONE
Recipes used: D, E, P, PO, ET
Build: PASS (Jellyfin.sln: 0 errors, 211 warnings = base)
Tests: PASS (Jellyfin.Providers.Tests 513/513 per step; Jellyfin.Server.Integration.Tests under the integration
       lock: 1007 pass, 0 fail, 3 skipped, 39 min). Known-flaky
       MergeImages_StoredTimeTruncatedToMicroseconds_NoChange(Backdrop, 2) failed once in a per-step run
       (after the first commit) and passed alone.
Commits: 48f1fd1c6b c7a3ed1fec aeed7b0612 c0094d0c24 f0dcccceff 42142a3c75 c1da6b821d bec37313fd a158d1c584
         375b96828c 88e4c10357 3dc2b46ca9 03e8367194 7935e275c0
Candidate recipes: (1) merge a nested `if` whose outer body is only the inner `if` into one condition
  (`if (a) { if (b) { S } }` -> `if (a && b) { S }`): the season blocks of GetStandardSavePath each made a
  bump that only a chain of ET tails could remove (four methods called one from the next); with such a
  recipe plus P they could have stayed one flat sequence. (2) Amendment to rule 1 or PO: a PO step that is
  FLAT only because a frozen method keeps Excess Number of Function Arguments in the file may be kept as a
  pair with the step it enables, measured against the score before it, as Recipe S allows for a FLAT split
  (GetSavePaths / GetStandardSavePath, 42142a3c75).
Unsure about:
  - 42142a3c75 pairs PO (FLAT alone) with two Recipe E extractions (GetStandardFilename, GetLocalSavePath)
    that need its struct: without it each takes five parameters (WORSE). Rule 1 allows a two-recipe commit
    only when each step alone is FLAT; here the second is WORSE alone. For review.
  - 7935e275c0 uses PO's public-method exception on both public SaveImage overloads (ImageSaveTarget,
    ImageSaveOptions, public nested structs with the CA1034 pragma; ProviderManager's two calls build them).
    MediaBrowser.Providers is no plugin package and ImageSaver implements no package member, but the
    recipe's check `git grep -n "SaveImage(" -- tests` is not empty: its three hits are Moq setups of
    IProviderManager.SaveImage, a different method; no test calls ImageSaver.SaveImage. mimeType stays a
    plain parameter, because ArgumentException.ThrowIfNullOrEmpty takes its argument expression as the
    parameter name; imageIndex, which the method assigns, is copied into a local first (PO step 5). A
    CancellationToken travels inside each struct.
  - nameof(imageIndex) in GetCompatibleSavePaths: that method was left out of the PO runs so the exception's
    parameter name stays "imageIndex" (the guard does not see nameof).
  - ET in GetCompatibleSavePaths moves nested blocks that return on every path (the shape of ET's own
    Before/After), not the method's last statements; ET in GetStandardSavePath is applied four times in one
    commit, each time to the tail of the method the previous application created.
  - Recipe D (48f1fd1c6b): seven season-path copies differing in the suffix literal; in
    GetCompatibleSavePaths the copies were wrapped in `new[] { ... }`, so only the shared statements and the
    Path.Combine expression moved, the array creation stayed at the call site.
  - The Primitive Obsession group (03e8367194) adds eight small private structs; the smell cleared only with
    the eighth run (measured one run at a time from the fifth on).
  - Functional bug noticed, not fixed: when there is more than one save path and the source stream cannot
    seek, it is copied into a MemoryStream whose Position is left at the end; the save loop resets Position
    only for the second and later paths, so the first path is written from the end of the stream (an empty
    file). Now in GetSeekableSourceAsync / SaveImageToLocationsAsync, unchanged. The retry path of
    SaveImageToLocation likewise rewrites from wherever the failed attempt left the stream.
  - ImageSaver had no mutation score; the integration acceptance suites (ImageSaving, LocalImage,
    ImageSavePaths among them) pass.
```
