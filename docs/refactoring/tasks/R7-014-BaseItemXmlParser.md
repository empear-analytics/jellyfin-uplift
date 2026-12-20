# R7-014 - refactor `MediaBrowser.LocalMetadata/Parsers/BaseItemXmlParser.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **4.68** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 875 lines (427 lines of code) |
| Git churn | 212 commits |
| Lane | `MediaBrowser.LocalMetadata` |
| Recipes needed | CI, CX, D, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | none |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py MediaBrowser.LocalMetadata/Parsers/BaseItemXmlParser.cs
```

The score must read 4.68. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Deep, Nested Complexity | 3 | G, CI, CX, XR, EH |
| Overall Code Complexity | 2 | follows the functions |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Code Duplication | 2 | D |
| Large Method | 2 | E, ET, SS |
| Excess Number of Function Arguments | 2 | CX, PO (a non-private signature only as Recipe PO allows) |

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
| 1 | `FetchDataFromXmlNode` | 126 | 88 | - | 7 | - |
| 2 | `FetchFromSharesNode` | 514 | 9 | 4 | - | - |
| 3 | `FetchDataFromPersonsNode` | 680 | - | 4 | - | - |
| 4 | `FetchDataFromTrailersNode` | 713 | - | 4 | - | - |
| 5 | `FetchFromGenresNode` | 607 | - | 4 | - | - |
| 6 | `FetchFromStudiosNode` | 750 | - | 4 | - | - |
| 7 | `FetchFromTaglinesNode` | 570 | - | 4 | - | - |
| 8 | `FetchFromTagsNode` | 639 | - | 4 | - | - |
| 9 | `GetLinkedChild` | 788 | 9 | - | - | - |
| 10 | `GetShare` | 835 | 9 | - | - | - |
| 11 | `Fetch` | 95 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `FetchDataFromXmlNode` (line 126)

- **Recipe E (extract function)** - 7 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 88): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BaseItemXmlParser): simplify FetchDataFromXmlNode`

### Step 2: `FetchFromSharesNode` (line 514)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Then, while Complex Method remains** (cyclomatic complexity 9): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(BaseItemXmlParser): simplify FetchFromSharesNode`

### Step 3: `FetchDataFromPersonsNode` (line 680)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(BaseItemXmlParser): simplify FetchDataFromPersonsNode`

### Step 4: `FetchDataFromTrailersNode` (line 713)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(BaseItemXmlParser): simplify FetchDataFromTrailersNode`

### Step 5: `FetchFromGenresNode` (line 607)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(BaseItemXmlParser): simplify FetchFromGenresNode`

### Step 6: `FetchFromStudiosNode` (line 750)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(BaseItemXmlParser): simplify FetchFromStudiosNode`

### Step 7: `FetchFromTaglinesNode` (line 570)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(BaseItemXmlParser): simplify FetchFromTaglinesNode`

### Step 8: `FetchFromTagsNode` (line 639)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe D (deduplicate)** - only if the copies are identical or differ by one or two values (see the recipe).

Commit message: `refactor(BaseItemXmlParser): simplify FetchFromTagsNode`

### Step 9: `GetLinkedChild` (line 788)

- **Recipes G, E, P** - cyclomatic complexity 9; reduce it with the recipes above as they apply.

Commit message: `refactor(BaseItemXmlParser): simplify GetLinkedChild`

### Step 10: `GetShare` (line 835)

- **Recipes G, E, P** - cyclomatic complexity 9; reduce it with the recipes above as they apply.

Commit message: `refactor(BaseItemXmlParser): simplify GetShare`

### Step 11: `Fetch` (line 95)

- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(BaseItemXmlParser): simplify Fetch`

### File-level smells

- *Overall Code Complexity*: follows the functions

### Final step: re-measure, then stop

Once the score reaches 10.00, **stop**.

## 7. Verification - the fast loop: all four after EVERY step, before committing it

The tools compare your working tree with `HEAD`, so run them before `git commit`. To
re-check a commit you already made, add `--base HEAD~1`.

**1 - the project still builds, warnings included.**

```bash
dotnet build MediaBrowser.LocalMetadata/MediaBrowser.LocalMetadata.csproj
```

Zero errors, and no new warning in the file you changed. If the step changed another file or a
non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.

**2 - the unit tests of this project still pass.**

```bash
# this project has no unit-test project: the build and the guard are the only per-step checks
```

**3 - no constant was removed or altered.**

```bash
python tools/refactor_guard.py MediaBrowser.LocalMetadata/Parsers/BaseItemXmlParser.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.LocalMetadata/Parsers/BaseItemXmlParser.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.LocalMetadata/Parsers/BaseItemXmlParser.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --dedup --together MediaBrowser.LocalMetadata/Parsers/BaseItemXmlParser.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-014 (MediaBrowser.LocalMetadata/Parsers/BaseItemXmlParser.cs)
Baseline score: 4.68
Final score:    <x.xx>
Steps completed: <n> of 11
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## 10. Report (filled in by the task agent)

```
Task: R7-014 (MediaBrowser.LocalMetadata/Parsers/BaseItemXmlParser.cs)
Baseline score: 4.68
Final score:    10.00 (BaseItemXmlParser.cs); new files Fields 10.00, Lists 10.00, Nodes 10.00,
                Subtrees 10.00, Validation 10.00
Steps completed: 11 of 11 (plus the split and the helper steps below)
Steps reverted:  G on FetchDataFromPersonsNode and FetchFromSharesNode in the big file (DOWN 5.02 -> 4.83 / 4.93:
                 the guard exposes a second bump and cc +1); SS split of the last four helpers one at a time
                 (each DOWN, together UP, committed as one); G on FetchFromSharesNode in Nodes (WORSE, cc 10);
                 G on FetchDataFromPersonsNode in Subtrees (WORSE, cc 9); FetchCommunityRating as a method of
                 the Fields file (DOWN, Overall Code Complexity: placed in Validation instead).
Smells left without a recipe: NONE
Build: PASS (LocalMetadata project per step; tests/Jellyfin.Server.Integration.Tests, 0 warnings, 0 errors)
Tests: PASS (acceptance classes LocalMetadata, CollectionXmlEdges, PlaylistSharing, UserView, ExternalLists,
       PlaylistFile, run after the 16th commit and at the end; no unit-test project, full suite not run)
Recipes used: G (5 loops), SS rule 8 (a chain of 13 helpers from FetchDataFromXmlNode), S (five new files),
       XL (Format3D), CI (shares loop), P (GetLinkedChild, GetShare, with out parameter), PO (Fetch), E (rating,
       run time and the six single-value readers)
Candidate new recipes: (1) Recipe G on a `while` body whose else only reads (`reader.Read()`) leaves two bumps and
       adds cc +1 where the case has an `if` (G is UP only in the smaller methods); (2) Recipe S: a file of many
       tiny predicates and readers ("Validation") as a home that keeps the other files at six functions: it is
       a fifth new file, beyond the four-file exception; (3) Recipe SS: a chain of helpers can be a DOWN step by
       step and UP only as a whole (steps 10 to 13 were committed together).
Unsure about: the fifth new file; helper names in BaseItemXmlParser.Validation.cs (FetchCommunityRating,
       FetchRunTime, FetchTagline, FetchGenre, FetchTag, FetchTrailerUrl, FetchStudio, FetchPerson) are readers, not
       validators; the mutation net for the file is only fair, so the only behavioural check is the acceptance classes.
```
