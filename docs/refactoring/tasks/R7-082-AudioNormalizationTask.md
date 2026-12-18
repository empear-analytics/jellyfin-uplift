# R7-082 - refactor `Emby.Server.Implementations/ScheduledTasks/Tasks/AudioNormalizationTask.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **7.95** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 296 lines (163 lines of code) |
| Git churn | 20 commits |
| Lane | `Emby.Server.Implementations` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, SS, XL, XR |
| Smells without a recipe | Constructor Over-Injection |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py Emby.Server.Implementations/ScheduledTasks/Tasks/AudioNormalizationTask.cs
```

The score must read 7.95. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Bumpy Road Ahead | 3 | E, ET, CI, CX, XL, XR, EH |
| Deep, Nested Complexity | 3 | G, CI, CX, XR, EH |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Complex Conditional | 2 | P |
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
| 1 | `ExecuteAsync` | 80 | 17 | 4 | 4 | 2 |
| 2 | `CalculateLUFSAsync` | 228 | 10 | - | - | - |
| 3 | `AudioNormalizationTask` | 48 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `ExecuteAsync` (line 80)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe E (extract function)** - 4 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 17): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(AudioNormalizationTask): simplify ExecuteAsync`

### Step 2: `CalculateLUFSAsync` (line 228)

- **Recipes G, E, P** - cyclomatic complexity 10; reduce it with the recipes above as they apply.

Commit message: `refactor(AudioNormalizationTask): simplify CalculateLUFSAsync`

### Step 3: `AudioNormalizationTask` (line 48)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(AudioNormalizationTask): simplify AudioNormalizationTask`

### Final step: re-measure, then stop

Once the score reaches 10.00, **stop**.

## 7. Verification - the fast loop: all four after EVERY step, before committing it

The tools compare your working tree with `HEAD`, so run them before `git commit`. To
re-check a commit you already made, add `--base HEAD~1`.

**1 - the project still builds, warnings included.**

```bash
dotnet build Emby.Server.Implementations/Emby.Server.Implementations.csproj
```

Zero errors, and no new warning in the file you changed. If the step changed another file or a
non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.

**2 - the unit tests of this project still pass.**

```bash
dotnet test tests/Jellyfin.Server.Implementations.Tests
```

**3 - no constant was removed or altered.**

```bash
python tools/refactor_guard.py Emby.Server.Implementations/ScheduledTasks/Tasks/AudioNormalizationTask.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py Emby.Server.Implementations/ScheduledTasks/Tasks/AudioNormalizationTask.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- Emby.Server.Implementations/ScheduledTasks/Tasks/AudioNormalizationTask.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together Emby.Server.Implementations/ScheduledTasks/Tasks/AudioNormalizationTask.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-082 (Emby.Server.Implementations/ScheduledTasks/Tasks/AudioNormalizationTask.cs)
Baseline score: 7.95
Final score:    <x.xx>
Steps completed: <n> of 3
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## 10. Report (filled in)

```
Task: R7-082 (Emby.Server.Implementations/ScheduledTasks/Tasks/AudioNormalizationTask.cs)
Baseline score: 7.95
Final score:    9.68 (AudioNormalizationTask.cs); 10.00 (new AudioNormalizationTask.Lufs.cs)
Steps completed: 6 commits (3 of 3 task steps; Step 3, the constructor, has no recipe)
Steps reverted:  2 trial steps, both DOWN on Overall Code Complexity before the split
                 (CalculateTrackLufsAsync extraction 8.95 -> 8.54; ReadLufsAsync extraction 8.95 -> 8.41);
                 both were retried after the split and kept
Smells left without a recipe: Constructor Over-Injection (6 arguments, frozen public constructor)
Build: PASS (Emby.Server.Implementations and tests/Jellyfin.Server.Integration.Tests, 0 warnings)
Tests: PASS (Jellyfin.Server.Implementations.Tests 1102 passed; acceptance classes AudioNormalization
       and XmlTvSource 1/1 each; full integration suite not run, as instructed)
Commits: 73abd3b985 ad7b4a6261 cf0577f315 9dba5f2322 1d142a6908 a2c27ead27
Recipes used: E (interval save, album, track and LUFS reading extractions), D (the interval block, twice,
              guard --dedup), S (split, FLAT, enables the track extraction; --together), P (IsTrackWithoutLufs)
Candidate new recipes: none
Unsure about: nothing. Guard with --base start --dedup --together over both files passes (one copy of
              literal 1 fewer, every value present).
```

Scores: 7.95 -> 8.02 (interval save) -> 8.95 (album) -> split FLAT 8.95 -> 9.68 (track, main file; Lufs file 9.38)
-> Lufs file 9.68 (predicate) -> 10.00 (ReadLufsAsync). ExecuteAsync is now below every threshold.
