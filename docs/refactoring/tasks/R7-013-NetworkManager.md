# R7-013 - refactor `src/Jellyfin.Networking/Manager/NetworkManager.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **4.58** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 1272 lines (570 lines of code) |
| Git churn | 127 commits |
| Lane | `src/Jellyfin.Networking` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | none |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py src/Jellyfin.Networking/Manager/NetworkManager.cs
```

The score must read 4.58. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Deep, Nested Complexity | 3 | G, CI, CX, XR, EH |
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
| 1 | `GetBindAddress` | 877 | 25 | - | 3 | 8 |
| 2 | `GetAllBindInterfaces` | 807 | 13 | - | - | 3 |
| 3 | `InitializeOverrides` | 472 | 11 | - | 3 | - |
| 4 | `FilterBindSettings` | 371 | 14 | - | 2 | - |
| 5 | `GetInterfacesCore` | 228 | 12 | - | 2 | - |
| 6 | `MatchesPublishedServerUrl` | 1066 | 12 | - | - | 4 |
| 7 | `MatchesBindInterface` | 1154 | - | - | 2 | 2 |
| 8 | `WarnIfPublishedUrlBasePathDiffers` | 597 | 10 | - | - | - |
| 9 | `CheckIfLanAndNotExcluded` | 1037 | - | 4 | - | - |
| 10 | `UpdateSettings` | 643 | - | 4 | - | - |
| 11 | `InitializeRemote` | 434 | - | - | 2 | - |
| 12 | `IsInLocalNetwork` | 1022 | - | - | - | 2 |
| 13 | `TryParseInterface` | 712 | - | - | - | 2 |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `GetBindAddress` (line 877)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 8 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 25): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(NetworkManager): simplify GetBindAddress`

### Step 2: `GetAllBindInterfaces` (line 807)

- **Recipe P (named predicate)** - 3 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 13): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (6 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(NetworkManager): simplify GetAllBindInterfaces`

### Step 3: `InitializeOverrides` (line 472)

- **Recipe E (extract function)** - 3 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 11): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(NetworkManager): simplify InitializeOverrides`

### Step 4: `FilterBindSettings` (line 371)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 14): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(NetworkManager): simplify FilterBindSettings`

### Step 5: `GetInterfacesCore` (line 228)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 12): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(NetworkManager): simplify GetInterfacesCore`

### Step 6: `MatchesPublishedServerUrl` (line 1066)

- **Recipe P (named predicate)** - 4 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 12): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(NetworkManager): simplify MatchesPublishedServerUrl`

### Step 7: `MatchesBindInterface` (line 1154)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(NetworkManager): simplify MatchesBindInterface`

### Step 8: `WarnIfPublishedUrlBasePathDiffers` (line 597)

- **Recipes G, E, P** - cyclomatic complexity 10; reduce it with the recipes above as they apply.

Commit message: `refactor(NetworkManager): simplify WarnIfPublishedUrlBasePathDiffers`

### Step 9: `CheckIfLanAndNotExcluded` (line 1037)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.

Commit message: `refactor(NetworkManager): simplify CheckIfLanAndNotExcluded`

### Step 10: `UpdateSettings` (line 643)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.

Commit message: `refactor(NetworkManager): simplify UpdateSettings`

### Step 11: `InitializeRemote` (line 434)

- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.

Commit message: `refactor(NetworkManager): simplify InitializeRemote`

### Step 12: `IsInLocalNetwork` (line 1022)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(NetworkManager): simplify IsInLocalNetwork`

### Step 13: `TryParseInterface` (line 712)

- **Recipe P (named predicate)** - 2 complex conditional expression(s).

Commit message: `refactor(NetworkManager): simplify TryParseInterface`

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
dotnet build src/Jellyfin.Networking/Jellyfin.Networking.csproj
```

Zero errors, and no new warning in the file you changed. If the step changed another file or a
non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.

**2 - the unit tests of this project still pass.**

```bash
dotnet test tests/Jellyfin.Networking.Tests
```

**3 - no constant was removed or altered.**

```bash
python tools/refactor_guard.py src/Jellyfin.Networking/Manager/NetworkManager.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py src/Jellyfin.Networking/Manager/NetworkManager.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- src/Jellyfin.Networking/Manager/NetworkManager.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together src/Jellyfin.Networking/Manager/NetworkManager.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-013 (src/Jellyfin.Networking/Manager/NetworkManager.cs)
Baseline score: 4.58
Final score:    <x.xx>
Steps completed: <n> of 13
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```
