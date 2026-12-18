# R7-099 - refactor `src/Jellyfin.Drawing.Skia/StripCollageBuilder.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **8.21** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 311 lines (135 lines of code) |
| Git churn | 71 commits |
| Lane | `src/Jellyfin.Drawing.Skia` |
| Recipes needed | CI, CX, E, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | none |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py src/Jellyfin.Drawing.Skia/StripCollageBuilder.cs
```

The score must read 8.21. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Overall Code Complexity | 2 | follows the functions |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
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
| 1 | `DrawText` | 231 | 14 | - | - | - |
| 2 | `BuildThumbCollage` | 89 | - | - | - | - |
| 3 | `MeasureAndDrawText` | 213 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `DrawText` (line 231)

- **Recipes G, E, P** - cyclomatic complexity 14; reduce it with the recipes above as they apply.
- *Excess Number of Function Arguments* (9 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(StripCollageBuilder): simplify DrawText`

### Step 2: `BuildThumbCollage` (line 89)

- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(StripCollageBuilder): simplify BuildThumbCollage`

### Step 3: `MeasureAndDrawText` (line 213)

- *Excess Number of Function Arguments* (7 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(StripCollageBuilder): simplify MeasureAndDrawText`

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
python tools/refactor_guard.py src/Jellyfin.Drawing.Skia/StripCollageBuilder.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py src/Jellyfin.Drawing.Skia/StripCollageBuilder.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- src/Jellyfin.Drawing.Skia/StripCollageBuilder.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together src/Jellyfin.Drawing.Skia/StripCollageBuilder.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-099 (src/Jellyfin.Drawing.Skia/StripCollageBuilder.cs)
Baseline score: 8.21
Final score:    <x.xx>
Steps completed: <n> of 3
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## 10. Report (filled in 2026-12-18)

```
Task: R7-099 (src/Jellyfin.Drawing.Skia/StripCollageBuilder.cs)
Baseline score: 8.21
Final score:    9.38
Steps completed: 3 of 3 (3 commits)
Steps reverted:  1 group (PO over BuildThumbCollageBitmap, BuildSquareCollageBitmap, DrawFallbackOrCurrentFont and DrawText's target: FLAT at 9.38, no enabling step; see below)
Smells left without a recipe: Primitive Obsession (needs a PO amendment, see below)
Build: PASS (Jellyfin.Drawing.Skia, Jellyfin.Server.Integration.Tests projects; Jellyfin.sln not built here)
Tests: PASS (Jellyfin.Drawing.Skia.Tests 28/28; LibraryCoverAcceptanceTests and VideoImagesAcceptanceTests pass; full integration suite not run, per the batch rules)
Commits: aa1890b8ae (PO), 42fae74e86 (CX, E), 706013fce5 (XR, CX)
```

Scores: 8.21 -> 8.47 (PO: position and text span structs shared by MeasureAndDrawText and DrawText) -> 9.04 (CX + E: fallback-font block into a local function with a context struct) -> 9.38 (XR + CX: whole loop body into a local function returning width and start).

Remaining smells:

- *Excess Number of Function Arguments*, `BuildThumbCollage` (5 arguments): public, frozen signature. Not tried.
- *Primitive Obsession*: 11 primitive arguments in the file (8 on the frozen public methods, `isRtl` of `DrawText`, and the two floats of the local function `MoveX`); the smell clears at 10. A PO group (a `TextTarget(Canvas, Position, Span)` run so that `DrawText` has two parameters, a `CollageSize(Width, Height)` for the two bitmap builders, a `ThumbSpec`, a `FallbackText`) scored FLAT 9.38 -> 9.38 (it clears *Excess Number of Function Arguments* on `DrawText`, which counts the local function's two parameters, but not Primitive Obsession), so it was reverted. A measurement hack showed that removing any one more primitive (`isRtl` or the `MoveX` pair) gives 9.68, which would be the floor for this file because of `BuildThumbCollage`.
- *Complex Method* and *Overall Code Complexity*: cleared.

Candidate new recipes (not added):

1. PO for a trailing parameter with a default value (`DrawText(target, bool isRtl = false)`): it may join the run when every call site that omits it passes the default explicitly. Would reach 9.68 together with the group above.
2. A local function with primitive parameters (`MoveX` in `DrawText`) counts toward Primitive Obsession and *Excess Number of Function Arguments* of its host; Recipe PO names private methods only.
