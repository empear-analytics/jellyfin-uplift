# R7-019 - refactor `MediaBrowser.MediaEncoding/Subtitles/SubtitleEncoder.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **5.50** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 1058 lines (560 lines of code) |
| Git churn | 196 commits |
| Lane | `MediaBrowser.MediaEncoding` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | Constructor Over-Injection |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py MediaBrowser.MediaEncoding/Subtitles/SubtitleEncoder.cs
```

The score must read 5.50. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Overall Code Complexity | 2 | follows the functions |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Complex Conditional | 2 | P |
| Excess Number of Function Arguments | 2 | CX, PO (a non-private signature only as Recipe PO allows) |
| Constructor Over-Injection | 2 | none - report it |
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
| 1 | `ExtractAllExtractableSubtitlesMKS` | 568 | 19 | - | 2 | - |
| 2 | `ExtractAllExtractableSubtitlesInternal` | 647 | 14 | - | 2 | - |
| 3 | `ExtractSubtitlesForFile` | 707 | 14 | - | 3 | - |
| 4 | `GetSubtitleFileCharacterSet` | 974 | 9 | - | - | 4 |
| 5 | `ISubtitleEncoder.GetSubtitles` | 119 | - | - | - | 2 |
| 6 | `ExtractAllExtractableSubtitles` | 515 | 12 | - | - | - |
| 7 | `TryGetWriter` | 269 | 9 | - | - | - |
| 8 | `ConvertSubtitles` | 77 | - | - | - | - |
| 9 | `ConvertTextSubtitleToSrtInternal` | 446 | - | - | - | 3 |
| 10 | `ExtractTextSubtitle` | 795 | - | - | - | - |
| 11 | `ExtractTextSubtitleInternal` | 825 | - | - | - | - |
| 12 | `GetExtractableSubtitleFormat` | 470 | - | - | - | 2 |
| 13 | `GetSubtitleStream` | 181 | - | - | - | 3 |
| 14 | `SubtitleEncoder` | 57 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `ExtractAllExtractableSubtitlesMKS` (line 568)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 19): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(SubtitleEncoder): simplify ExtractAllExtractableSubtitlesMKS`

### Step 2: `ExtractAllExtractableSubtitlesInternal` (line 647)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 14): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(SubtitleEncoder): simplify ExtractAllExtractableSubtitlesInternal`

### Step 3: `ExtractSubtitlesForFile` (line 707)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 14): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(SubtitleEncoder): simplify ExtractSubtitlesForFile`

### Step 4: `GetSubtitleFileCharacterSet` (line 974)

- **Recipe P (named predicate)** - 4 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 9): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(SubtitleEncoder): simplify GetSubtitleFileCharacterSet`

### Step 5: `ISubtitleEncoder.GetSubtitles` (line 119)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- *Excess Number of Function Arguments* (8 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(SubtitleEncoder): simplify ISubtitleEncoder.GetSubtitles`

### Step 6: `ExtractAllExtractableSubtitles` (line 515)

- **Recipes G, E, P** - cyclomatic complexity 12; reduce it with the recipes above as they apply.

Commit message: `refactor(SubtitleEncoder): simplify ExtractAllExtractableSubtitles`

### Step 7: `TryGetWriter` (line 269)

- **Recipes G, E, P** - cyclomatic complexity 9; reduce it with the recipes above as they apply.

Commit message: `refactor(SubtitleEncoder): simplify TryGetWriter`

### Step 8: `ConvertSubtitles` (line 77)

- *Excess Number of Function Arguments* (6 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(SubtitleEncoder): simplify ConvertSubtitles`

### Step 9: `ConvertTextSubtitleToSrtInternal` (line 446)

- **Recipe P (named predicate)** - 3 complex conditional expression(s).

Commit message: `refactor(SubtitleEncoder): simplify ConvertTextSubtitleToSrtInternal`

### Step 10: `ExtractTextSubtitle` (line 795)

- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(SubtitleEncoder): simplify ExtractTextSubtitle`

### Step 11: `ExtractTextSubtitleInternal` (line 825)

- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(SubtitleEncoder): simplify ExtractTextSubtitleInternal`

### Step 12: `GetExtractableSubtitleFormat` (line 470)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(SubtitleEncoder): simplify GetExtractableSubtitleFormat`

### Step 13: `GetSubtitleStream` (line 181)

- **Recipe P (named predicate)** - 3 complex conditional expression(s).

Commit message: `refactor(SubtitleEncoder): simplify GetSubtitleStream`

### Step 14: `SubtitleEncoder` (line 57)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(SubtitleEncoder): simplify SubtitleEncoder`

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
python tools/refactor_guard.py MediaBrowser.MediaEncoding/Subtitles/SubtitleEncoder.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.MediaEncoding/Subtitles/SubtitleEncoder.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.MediaEncoding/Subtitles/SubtitleEncoder.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together MediaBrowser.MediaEncoding/Subtitles/SubtitleEncoder.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-019 (MediaBrowser.MediaEncoding/Subtitles/SubtitleEncoder.cs)
Baseline score: 5.50
Final score:    <x.xx>
Steps completed: <n> of 14
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```
