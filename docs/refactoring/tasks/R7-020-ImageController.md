# R7-020 - refactor `Jellyfin.Api/Controllers/ImageController.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **5.52** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 2090 lines (1185 lines of code) |
| Git churn | 86 commits |
| Lane | `Jellyfin.Api` |
| Recipes needed | CI, CX, D, E, EH, ET, G, OR, P, PO, S, SS, XL, XR |
| Smells without a recipe | Constructor Over-Injection |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py Jellyfin.Api/Controllers/ImageController.cs
```

The score must read 5.52. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Lines of Code in a Single File | 2 | S (not first) |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Complex Conditional | 2 | P |
| Code Duplication | 2 | D |
| Large Method | 2 | E, ET, SS |
| Excess Number of Function Arguments | 2 | CX, PO (a non-private signature only as Recipe PO allows) |
| Constructor Over-Injection | 2 | none - report it |
| Primitive Obsession | 2 | PO |

This file also trips **Lines of Code in a Single File**. Splitting it (Recipe S) is never the first step:
work the steps below once, then split when they stall on the file's size, and keep going on the new files.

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
| 1 | `GetImageInternal` | 1826 | 17 | - | 2 | - |
| 2 | `GetImageResult` | 2000 | 12 | - | 3 | 2 |
| 3 | `GetItemImageInfos` | 470 | 9 | - | 2 | - |
| 4 | `GetArtistImage` | 789 | - | - | - | - |
| 5 | `GetGenreImage` | 867 | - | - | - | - |
| 6 | `GetGenreImageByIndex` | 945 | - | - | - | - |
| 7 | `GetItemImage` | 555 | - | - | - | - |
| 8 | `GetItemImage2` | 711 | - | - | - | - |
| 9 | `GetItemImageByIndex` | 633 | - | - | - | - |
| 10 | `GetMusicGenreImage` | 1023 | - | - | - | - |
| 11 | `GetMusicGenreImageByIndex` | 1101 | - | - | - | - |
| 12 | `GetPersonImage` | 1179 | - | - | - | - |
| 13 | `GetPersonImageByIndex` | 1257 | - | - | - | - |
| 14 | `GetStudioImage` | 1335 | - | - | - | - |
| 15 | `GetStudioImageByIndex` | 1413 | - | - | - | - |
| 16 | `GetUserImageByIndexLegacy` | 1615 | - | - | - | - |
| 17 | `GetUserImageLegacy` | 1559 | - | - | - | - |
| 18 | `DeleteItemImage` | 300 | - | - | - | - |
| 19 | `DeleteItemImageByIndex` | 328 | - | - | - | - |
| 20 | `GetClientSupportedFormats` | 1937 | - | - | 2 | - |
| 21 | `SetItemImage` | 358 | - | - | - | - |
| 22 | `SetItemImageByIndex` | 401 | - | - | - | - |
| 23 | `TryGetImageExtensionFromContentType` | 2080 | - | - | - | 2 |
| 24 | `UpdateItemImageIndex` | 443 | - | - | - | - |
| 25 | `ImageController` | 65 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `GetImageInternal` (line 1826)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 17): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (19 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageController): simplify GetImageInternal`

### Step 2: `GetImageResult` (line 2000)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 12): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(ImageController): simplify GetImageResult`

### Step 3: `GetItemImageInfos` (line 470)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 9): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(ImageController): simplify GetItemImageInfos`

### Step 4: `GetArtistImage` (line 789)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (17 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageController): simplify GetArtistImage`

### Step 5: `GetGenreImage` (line 867)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (17 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageController): simplify GetGenreImage`

### Step 6: `GetGenreImageByIndex` (line 945)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (17 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageController): simplify GetGenreImageByIndex`

### Step 7: `GetItemImage` (line 555)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (17 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageController): simplify GetItemImage`

### Step 8: `GetItemImage2` (line 711)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (17 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageController): simplify GetItemImage2`

### Step 9: `GetItemImageByIndex` (line 633)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (17 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageController): simplify GetItemImageByIndex`

### Step 10: `GetMusicGenreImage` (line 1023)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (17 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageController): simplify GetMusicGenreImage`

### Step 11: `GetMusicGenreImageByIndex` (line 1101)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (17 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageController): simplify GetMusicGenreImageByIndex`

### Step 12: `GetPersonImage` (line 1179)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (17 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageController): simplify GetPersonImage`

### Step 13: `GetPersonImageByIndex` (line 1257)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (17 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageController): simplify GetPersonImageByIndex`

### Step 14: `GetStudioImage` (line 1335)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (17 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageController): simplify GetStudioImage`

### Step 15: `GetStudioImageByIndex` (line 1413)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (17 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageController): simplify GetStudioImageByIndex`

### Step 16: `GetUserImageByIndexLegacy` (line 1615)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (17 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageController): simplify GetUserImageByIndexLegacy`

### Step 17: `GetUserImageLegacy` (line 1559)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).
- *Excess Number of Function Arguments* (17 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(ImageController): simplify GetUserImageLegacy`

### Step 18: `DeleteItemImage` (line 300)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(ImageController): simplify DeleteItemImage`

### Step 19: `DeleteItemImageByIndex` (line 328)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(ImageController): simplify DeleteItemImageByIndex`

### Step 20: `GetClientSupportedFormats` (line 1937)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.

Commit message: `refactor(ImageController): simplify GetClientSupportedFormats`

### Step 21: `SetItemImage` (line 358)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(ImageController): simplify SetItemImage`

### Step 22: `SetItemImageByIndex` (line 401)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(ImageController): simplify SetItemImageByIndex`

### Step 23: `TryGetImageExtensionFromContentType` (line 2080)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(ImageController): simplify TryGetImageExtensionFromContentType`

### Step 24: `UpdateItemImageIndex` (line 443)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(ImageController): simplify UpdateItemImageIndex`

### Step 25: `ImageController` (line 65)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(ImageController): simplify ImageController`

### File-level smells

- *Lines of Code in a Single File*: S (not first)
- *Primitive Obsession*: PO

### Final step: re-measure, then stop

Once the score reaches 10.00, **stop**.

## 7. Verification - the fast loop: all four after EVERY step, before committing it

The tools compare your working tree with `HEAD`, so run them before `git commit`. To
re-check a commit you already made, add `--base HEAD~1`.

**1 - the project still builds, warnings included.**

```bash
dotnet build Jellyfin.Api/Jellyfin.Api.csproj
```

Zero errors, and no new warning in the file you changed. If the step changed another file or a
non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.

**2 - the unit tests of this project still pass.**

```bash
dotnet test tests/Jellyfin.Api.Tests
```

**3 - no constant was removed or altered.**

```bash
python tools/refactor_guard.py Jellyfin.Api/Controllers/ImageController.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py Jellyfin.Api/Controllers/ImageController.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- Jellyfin.Api/Controllers/ImageController.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --dedup --together Jellyfin.Api/Controllers/ImageController.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-020 (Jellyfin.Api/Controllers/ImageController.cs)
Baseline score: 5.52
Final score:    <x.xx>
Steps completed: <n> of 25
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```
