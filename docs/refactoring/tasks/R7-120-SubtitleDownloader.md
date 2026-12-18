# R7-120 - refactor `MediaBrowser.Providers/MediaInfo/SubtitleDownloader.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **8.59** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 213 lines (135 lines of code) |
| Git churn | 32 commits |
| Lane | `MediaBrowser.Providers` |
| Recipes needed | CI, CX, E, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | none |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py MediaBrowser.Providers/MediaInfo/SubtitleDownloader.cs
```

The score must read 8.59. If it does not, this file changed after the task was
written - stop and report that instead of proceeding.

## 3. What CodeScene flags here

| Smell | Severity (1-3) | Recipe |
| --- | --- | --- |
| Complex Method | 2 | G, E, P, ET, CI, SS, CX, XL, XR, OR |
| Complex Conditional | 2 | P |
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
| 1 | `DownloadSubtitles` | 32 | 15 | - | - | 5 |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `DownloadSubtitles` (line 32)

- **Recipe P (named predicate)** - 5 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 15): Recipes G, E, P as they apply, one recipe per commit.
- *Excess Number of Function Arguments* (11 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(SubtitleDownloader): simplify DownloadSubtitles`

### Final step: re-measure, then stop

Once the score reaches 10.00, **stop**.

## 7. Verification - the fast loop: all four after EVERY step, before committing it

The tools compare your working tree with `HEAD`, so run them before `git commit`. To
re-check a commit you already made, add `--base HEAD~1`.

**1 - the project still builds, warnings included.**

```bash
dotnet build MediaBrowser.Providers/MediaBrowser.Providers.csproj
```

Zero errors, and no new warning in the file you changed. If the step changed another file or a
non-private signature (Recipe PO's public exception), build `Jellyfin.sln` instead.

**2 - the unit tests of this project still pass.**

```bash
dotnet test tests/Jellyfin.Providers.Tests
```

**3 - no constant was removed or altered.**

```bash
python tools/refactor_guard.py MediaBrowser.Providers/MediaInfo/SubtitleDownloader.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py MediaBrowser.Providers/MediaInfo/SubtitleDownloader.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- MediaBrowser.Providers/MediaInfo/SubtitleDownloader.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together MediaBrowser.Providers/MediaInfo/SubtitleDownloader.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-120 (MediaBrowser.Providers/MediaInfo/SubtitleDownloader.cs)
Baseline score: 8.59
Final score:    <x.xx>
Steps completed: <n> of 1
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## 10. Report (filled in by the agent, 2026-12-18)

```
Task: R7-120 (MediaBrowser.Providers/MediaInfo/SubtitleDownloader.cs)
Baseline score: 8.59
Final score:    9.38
Steps completed: 2 (P: 8.59 -> 9.30; PO: 9.30 -> 9.38)
Steps reverted:  6 (see below)
Smells left without a recipe: NONE
Build: PASS (Providers project, 0 warnings; Integration.Tests project builds)
Tests: PASS (Jellyfin.Providers.Tests 513/513; SubtitleSkips and RemoteSubtitle acceptance classes pass)
Commits: bdd4aa59bb (P), 22374bf8d5 (PO), f780e0e0b4 (report)
```

Remaining smells:
- Excess Number of Function Arguments on the two public `DownloadSubtitles` overloads (10 each): frozen public signatures.
- Complex Method, private `DownloadSubtitles` cc 11: every extraction I tried (ET of the try block, E of the request build, E of the default-audio check, E of the Episode fields, each on its own and stacked) scored DOWN (9.38 -> 8.81 to 9.09) because a new method brings *Primitive Obsession* to the file. The file sits right at that threshold; the public overloads carry 13 primitive arguments that cannot change.
- Extending the PO struct to six members (disabled fetchers and order) alone: FLAT (9.38); with ET on top 9.09 DOWN, so not kept.

Recipes used: P, PO. Candidate new recipe: none; a way to clear *Primitive Obsession* when the primitives sit in frozen public signatures would unblock this file.
