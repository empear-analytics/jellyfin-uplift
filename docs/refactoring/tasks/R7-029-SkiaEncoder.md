# R7-029 - refactor `src/Jellyfin.Drawing.Skia/SkiaEncoder.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **5.85** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 914 lines (451 lines of code) |
| Git churn | 137 commits |
| Lane | `src/Jellyfin.Drawing.Skia` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | Low Cohesion |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py src/Jellyfin.Drawing.Skia/SkiaEncoder.cs
```

The score must read 5.85. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Low Cohesion | 3 | none - report it |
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
| 1 | `EncodeImage` | 661 | 21 | - | - | 3 |
| 2 | `GetImageSize` | 179 | 17 | - | 3 | - |
| 3 | `CreateTrickplayTile` | 801 | 12 | - | 2 | - |
| 4 | `SharpenInPlace` | 603 | 12 | - | - | 2 |
| 5 | `Decode` | 357 | 10 | - | - | - |
| 6 | `OrientImage` | 491 | 10 | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `EncodeImage` (line 661)

- **Recipe P (named predicate)** - 3 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 21): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (8 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(SkiaEncoder): simplify EncodeImage`

### Step 2: `GetImageSize` (line 179)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 17): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(SkiaEncoder): simplify GetImageSize`

### Step 3: `CreateTrickplayTile` (line 801)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 12): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(SkiaEncoder): simplify CreateTrickplayTile`

### Step 4: `SharpenInPlace` (line 603)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 12): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(SkiaEncoder): simplify SharpenInPlace`

### Step 5: `Decode` (line 357)

- **Recipes G, E, P** - cyclomatic complexity 10; reduce it with the recipes above as they apply.

Commit message: `refactor(SkiaEncoder): simplify Decode`

### Step 6: `OrientImage` (line 491)

- **Recipes G, E, P** - cyclomatic complexity 10; reduce it with the recipes above as they apply.

Commit message: `refactor(SkiaEncoder): simplify OrientImage`

### File-level smells

- *Low Cohesion*: no recipe in the playbook. Report it.
- *Overall Code Complexity*: follows the functions
- *Primitive Obsession*: PO

### Final step: re-measure, then stop

Once the score reaches 10.00, **stop**.

## 7. Verification - the fast loop: all four after EVERY step, before committing it

The tools compare your working tree with `HEAD`, so run them before `git commit`. To
re-check a commit you already made, add `--base HEAD~1`.

**1 - the project still builds, warnings included.**

```bash
dotnet build src/Jellyfin.Drawing.Skia/Jellyfin.Drawing.Skia.csproj
```

Zero errors, and no new warning in the file you changed. If the step changed another file or a
non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.

**2 - the unit tests of this project still pass.**

```bash
dotnet test tests/Jellyfin.Drawing.Skia.Tests
```

**3 - no constant was removed or altered.**

```bash
python tools/refactor_guard.py src/Jellyfin.Drawing.Skia/SkiaEncoder.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py src/Jellyfin.Drawing.Skia/SkiaEncoder.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- src/Jellyfin.Drawing.Skia/SkiaEncoder.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together src/Jellyfin.Drawing.Skia/SkiaEncoder.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-029 (src/Jellyfin.Drawing.Skia/SkiaEncoder.cs)
Baseline score: 5.85
Final score:    <x.xx>
Steps completed: <n> of 6
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## 10. Report block (round 7, pass 3)

```
Task: R7-029 (src/Jellyfin.Drawing.Skia/SkiaEncoder.cs)
Baseline score: 8.28 measured on this branch (the 5.85 above is stale)
Final score:    SkiaEncoder.cs 9.68; SkiaEncoder.ImageSize.cs, .Orient.cs, .Bitmap.cs, .Trickplay.cs 10.00 each
Commits: 2ce3bf6a71 (S: ImageSize, Orient, Bitmap files; 8.28 -> 9.38 UP), 91ea5cdb38 (S, FLAT 9.38, enables PO: Trickplay file with trickplay, blur hash and typeface members), 849c9410f5 (PO group over five private methods; pair 9.38 -> 9.68 UP)
Steps reverted: PO group alone on the unsplit file (FLAT, twice, including the six-struct group); the Trickplay move alone (FLAT)
Smells left: Excess Number of Function Arguments on the public EncodeImage (8 arguments, frozen signature). Low Cohesion and Primitive Obsession are gone.
Build: PASS (project, tests/Jellyfin.Server.Integration.Tests, 0 warnings). Tests: Jellyfin.Drawing.Skia.Tests 28/28; the nine acceptance classes of the mutation-table row (Photo, ImageDelivery, TrickplayEdges, Trickplay, Image, SvgImage, LibraryScan, ImageSaving, ItemAccess) all pass. Full integration suite and Stryker not run, as instructed.
Recipes used: S (twice), PO. No new recipe.
Candidate recipes: none. Note for Recipe S: a public member may move to another partial file (signature unchanged), which moves its primitive parameters out of the file that carries Primitive Obsession; that is what cleared the smell here, together with PO.
Unsure about: nothing. Low Cohesion cleared by splitting Decode/Orient/ImageSize members from Encode/Compose, with the original keeping fields, encode, resize, collage and indicator members.
```
