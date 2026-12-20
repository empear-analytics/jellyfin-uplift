# R7-006 - refactor `MediaBrowser.XbmcMetadata/Parsers/BaseNfoParser.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **3.91** / 10 (Red) |
| Exit target | **10.00** |
| File size | 1029 lines (545 lines of code) |
| Git churn | 266 commits |
| Lane | `MediaBrowser.XbmcMetadata` |
| Recipes needed | CI, CX, D, E, EH, ET, G, OR, P, SS, XL, XR |
| Smells without a recipe | Constructor Over-Injection |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py MediaBrowser.XbmcMetadata/Parsers/BaseNfoParser.cs
```

The score must read 3.91. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Deep, Nested Complexity | 3 | G, CI, CX, XR, EH |
| Overall Code Complexity | 2 | follows the functions |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Complex Conditional | 2 | P |
| Code Duplication | 2 | D |
| Large Method | 2 | E, ET, SS |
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
| 1 | `FetchDataFromXmlNode` | 263 | 102 | 5 | 9 | 2 |
| 2 | `Fetch` | 123 | 12 | - | 3 | - |
| 3 | `FetchFromRatingNode` | 954 | 11 | 6 | - | 2 |
| 4 | `FetchFromSubtitleNode` | 869 | 9 | - | 2 | - |
| 5 | `FetchFromVideoNode` | 803 | 18 | - | 2 | - |
| 6 | `FetchThumbNode` | 667 | 12 | - | 2 | - |
| 7 | `FetchFromRatingsNode` | 907 | 9 | 4 | - | - |
| 8 | `FetchFromStreamDetailsNode` | 767 | 9 | - | - | - |
| 9 | `GetImageType` | 1014 | 9 | - | - | - |
| 10 | `FetchFromFileInfoNode` | 734 | - | - | - | - |
| 11 | `ParseProviderLinks` | 229 | - | - | 2 | - |
| 12 | `BaseNfoParser` | 48 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `FetchDataFromXmlNode` (line 263)

- **Recipe G (guard clauses)** - nesting is 5, target is under 4.
- **Recipe E (extract function)** - 9 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 102): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BaseNfoParser): simplify FetchDataFromXmlNode`

### Step 2: `Fetch` (line 123)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 12): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BaseNfoParser): simplify Fetch`

### Step 3: `FetchFromRatingNode` (line 954)

- **Recipe G (guard clauses)** - nesting is 6, target is under 4.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 11): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BaseNfoParser): simplify FetchFromRatingNode`

### Step 4: `FetchFromSubtitleNode` (line 869)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 9): Recipes G, E, P as they apply, one recipe per commit.
- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(BaseNfoParser): simplify FetchFromSubtitleNode`

### Step 5: `FetchFromVideoNode` (line 803)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 18): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BaseNfoParser): simplify FetchFromVideoNode`

### Step 6: `FetchThumbNode` (line 667)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 12): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BaseNfoParser): simplify FetchThumbNode`

### Step 7: `FetchFromRatingsNode` (line 907)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Then, while Complex Method remains** (cyclomatic complexity 9): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BaseNfoParser): simplify FetchFromRatingsNode`

### Step 8: `FetchFromStreamDetailsNode` (line 767)

- **Recipes G, E, P** - cyclomatic complexity 9; reduce it with the recipes above as they apply.
- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(BaseNfoParser): simplify FetchFromStreamDetailsNode`

### Step 9: `GetImageType` (line 1014)

- **Recipes G, E, P** - cyclomatic complexity 9; reduce it with the recipes above as they apply.

Commit message: `refactor(BaseNfoParser): simplify GetImageType`

### Step 10: `FetchFromFileInfoNode` (line 734)

- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(BaseNfoParser): simplify FetchFromFileInfoNode`

### Step 11: `ParseProviderLinks` (line 229)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.

Commit message: `refactor(BaseNfoParser): simplify ParseProviderLinks`

### Step 12: `BaseNfoParser` (line 48)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(BaseNfoParser): simplify BaseNfoParser`

### File-level smells

- *Overall Code Complexity*: follows the functions

### Final step: re-measure, then stop

Once the score reaches 10.00, **stop**.

## 7. Verification - the fast loop: all four after EVERY step, before committing it

The tools compare your working tree with `HEAD`, so run them before `git commit`. To
re-check a commit you already made, add `--base HEAD~1`.

**1 - the project still builds, warnings included.**

```bash
dotnet build MediaBrowser.XbmcMetadata/MediaBrowser.XbmcMetadata.csproj
```

Zero errors, and no new warning in the file you changed. If the step changed another file or a
non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.

**2 - the unit tests of this project still pass.**

```bash
dotnet test tests/Jellyfin.XbmcMetadata.Tests
```

**3 - no constant was removed or altered.**

```bash
python tools/refactor_guard.py MediaBrowser.XbmcMetadata/Parsers/BaseNfoParser.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.XbmcMetadata/Parsers/BaseNfoParser.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.XbmcMetadata/Parsers/BaseNfoParser.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --dedup --together MediaBrowser.XbmcMetadata/Parsers/BaseNfoParser.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-006 (MediaBrowser.XbmcMetadata/Parsers/BaseNfoParser.cs)
Baseline score: 3.91
Final score:    <x.xx>
Steps completed: <n> of 12
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```
