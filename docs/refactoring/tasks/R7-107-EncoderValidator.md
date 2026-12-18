# R7-107 - refactor `MediaBrowser.MediaEncoding/Encoder/EncoderValidator.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **8.41** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 707 lines (420 lines of code) |
| Git churn | 138 commits |
| Lane | `MediaBrowser.MediaEncoding` |
| Recipes needed | CI, CX, D, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | none |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py MediaBrowser.MediaEncoding/Encoder/EncoderValidator.cs
```

The score must read 8.41. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Code Duplication | 2 | D |
| Primitive Obsession | 2 | PO |
| String Heavy Function Arguments | 2 | PO |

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
| 1 | `ValidateVersionInternal` | 243 | 9 | - | - | - |
| 2 | `CheckBitStreamFilterWithOption` | 515 | - | - | - | - |
| 3 | `CheckFilterWithOption` | 487 | - | - | - | - |
| 4 | `GetFFmpegVersion` | 306 | - | - | - | - |
| 5 | `GetFFmpegVersionInternal` | 338 | - | - | 2 | - |
| 6 | `ValidateVersion` | 219 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `ValidateVersionInternal` (line 243)

- **Recipes G, E, P** - cyclomatic complexity 9; reduce it with the recipes above as they apply.

Commit message: `refactor(EncoderValidator): simplify ValidateVersionInternal`

### Step 2: `CheckBitStreamFilterWithOption` (line 515)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(EncoderValidator): simplify CheckBitStreamFilterWithOption`

### Step 3: `CheckFilterWithOption` (line 487)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(EncoderValidator): simplify CheckFilterWithOption`

### Step 4: `GetFFmpegVersion` (line 306)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(EncoderValidator): simplify GetFFmpegVersion`

### Step 5: `GetFFmpegVersionInternal` (line 338)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.

Commit message: `refactor(EncoderValidator): simplify GetFFmpegVersionInternal`

### Step 6: `ValidateVersion` (line 219)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(EncoderValidator): simplify ValidateVersion`

### File-level smells

- *Primitive Obsession*: PO
- *String Heavy Function Arguments*: PO

### Final step: re-measure, then stop

Once the score reaches 10.00, **stop**.

## 7. Verification - the fast loop: all four after EVERY step, before committing it

The tools compare your working tree with `HEAD`, so run them before `git commit`. To
re-check a commit you already made, add `--base HEAD~1`.

**1 - the project still builds, warnings included.**

```bash
dotnet build MediaBrowser.MediaEncoding/MediaBrowser.MediaEncoding.csproj
```

Zero errors, and no new warning in the file you changed. If the step changed another file or a
non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.

**2 - the unit tests of this project still pass.**

```bash
dotnet test tests/Jellyfin.MediaEncoding.Tests
```

**3 - no constant was removed or altered.**

```bash
python tools/refactor_guard.py MediaBrowser.MediaEncoding/Encoder/EncoderValidator.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.MediaEncoding/Encoder/EncoderValidator.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.MediaEncoding/Encoder/EncoderValidator.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --dedup --together MediaBrowser.MediaEncoding/Encoder/EncoderValidator.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-107 (MediaBrowser.MediaEncoding/Encoder/EncoderValidator.cs)
Baseline score: 8.41
Final score:    <x.xx>
Steps completed: <n> of 6
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```


## 10. Report (filled in)

```
Task: R7-107 (MediaBrowser.MediaEncoding/Encoder/EncoderValidator.cs)
Baseline score: 8.41
Final score:    9.38
Steps completed: 3 of 6 (steps 2 and 3 became moot: the Code Duplication finding cleared with the first step)
Steps reverted:  2 PO probes (ProcessCommand struct for path+arguments, FLAT 9.38; struct with all four GetProcessOutput parameters, FLAT 9.38)
Smells left without a recipe: NONE
Build: PASS (project build; solution build not run)
Tests: PASS (Jellyfin.MediaEncoding.Tests 280 passed; acceptance classes EncoderVersions and VideoImages passed; full integration suite not run)
Commits: 82ed33fcd1 (D), then E ValidateVersionInternal, E GetFFmpegVersionInternal
Unsure about: Recipe D used for ValidateVersion/GetFFmpegVersion, which differ only in the value returned on failure (false/null); helper GetVersionOutput returns the output or null.
Remaining smells: Primitive Obsession and String Heavy Function Arguments - the primitive/string parameters are in public methods (CheckVaapiDeviceByDriverName, CheckFilterWithOption, CheckBitStreamFilterWithOption, CheckSupportedProberOption, ...), frozen; PO probes on the private GetProcessOutput/GetProcessExitCode were FLAT.
Recipes used: D, E
Candidate new recipes: none
```
