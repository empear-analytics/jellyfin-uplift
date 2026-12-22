# R7-025 - refactor `src/Jellyfin.LiveTv/Recordings/RecordingsManager.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **5.64** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 838 lines (474 lines of code) |
| Git churn | 8 commits |
| Lane | `src/Jellyfin.LiveTv` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | Constructor Over-Injection |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py src/Jellyfin.LiveTv/Recordings/RecordingsManager.cs
```

The score must read 5.64. If it does not, this file changed after the task was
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
| 1 | `RecordStream` | 304 | 10 | - | - | 2 |
| 2 | `GetRecordingPath` | 476 | 19 | - | 5 | - |
| 3 | `EnforceKeepUpTo` | 653 | 14 | - | - | - |
| 4 | `CreateRecordingFolders` | 182 | 9 | - | - | - |
| 5 | `EnsureFileUnique` | 778 | - | - | - | 2 |
| 6 | `GetAffectedBaseItem` | 639 | - | - | - | 2 |
| 7 | `GetRecorder` | 793 | - | - | - | 3 |
| 8 | `GetRecordingFolders` | 155 | - | - | - | 4 |
| 9 | `RecordingsManager` | 74 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `RecordStream` (line 304)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 10): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(RecordingsManager): simplify RecordStream`

### Step 2: `GetRecordingPath` (line 476)

- **Recipe E (extract function)** - 5 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 19): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(RecordingsManager): simplify GetRecordingPath`

### Step 3: `EnforceKeepUpTo` (line 653)

- **Recipes G, E, P** - cyclomatic complexity 14; reduce it with the recipes above as they apply.

Commit message: `refactor(RecordingsManager): simplify EnforceKeepUpTo`

### Step 4: `CreateRecordingFolders` (line 182)

- **Recipes G, E, P** - cyclomatic complexity 9; reduce it with the recipes above as they apply.

Commit message: `refactor(RecordingsManager): simplify CreateRecordingFolders`

### Step 5: `EnsureFileUnique` (line 778)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(RecordingsManager): simplify EnsureFileUnique`

### Step 6: `GetAffectedBaseItem` (line 639)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(RecordingsManager): simplify GetAffectedBaseItem`

### Step 7: `GetRecorder` (line 793)

- **Recipe P (named predicate)** - 3 complex conditional expression(s).

Commit message: `refactor(RecordingsManager): simplify GetRecorder`

### Step 8: `GetRecordingFolders` (line 155)

- **Recipe P (named predicate)** - 4 complex conditional expression(s).

Commit message: `refactor(RecordingsManager): simplify GetRecordingFolders`

### Step 9: `RecordingsManager` (line 74)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(RecordingsManager): simplify RecordingsManager`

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
dotnet build src/Jellyfin.LiveTv/Jellyfin.LiveTv.csproj
```

Zero errors, and no new warning in the file you changed. If the step changed another file or a
non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.

**2 - the unit tests of this project still pass.**

```bash
dotnet test tests/Jellyfin.LiveTv.Tests
```

**3 - no constant was removed or altered.**

```bash
python tools/refactor_guard.py src/Jellyfin.LiveTv/Recordings/RecordingsManager.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py src/Jellyfin.LiveTv/Recordings/RecordingsManager.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- src/Jellyfin.LiveTv/Recordings/RecordingsManager.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together src/Jellyfin.LiveTv/Recordings/RecordingsManager.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-025 (src/Jellyfin.LiveTv/Recordings/RecordingsManager.cs)
Baseline score: 5.64
Final score:    <x.xx>
Steps completed: <n> of 9
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```
