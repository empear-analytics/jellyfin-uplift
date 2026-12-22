# R7-036 - refactor `Emby.Server.Implementations/Playlists/PlaylistManager.cs`

| Field | Value |
| --- | --- |
| Baseline Code Health | **6.40** / 10 (Yellow) |
| Exit target | **10.00** |
| File size | 675 lines (372 lines of code) |
| Git churn | 112 commits |
| Lane | `Emby.Server.Implementations` |
| Recipes needed | CI, CX, E, EH, ET, G, OR, P, PO, SS, XL, XR |
| Smells without a recipe | Constructor Over-Injection |
| Suitable for | strongest available agent |
| Mutation score (Stryker / Mull) | - / - |

## 1. Read these first

- [`../PLAYBOOK.md`](../PLAYBOOK.md) - the only transformations you are allowed to apply.
- [`../README.md`](../README.md) - campaign rules and the definition of done.

## 2. Record the baseline before touching anything

```bash
python tools/codehealth_check.py Emby.Server.Implementations/Playlists/PlaylistManager.cs
```

The score must read 6.40. If it does not, this file changed after the task was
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
| 1 | `CreatePlaylist` | 80 | 20 | 4 | 2 | 2 |
| 2 | `SavePlaylistFile` | 364 | 28 | - | 5 | - |
| 3 | `AddToPlaylistInternal` | 216 | - | - | - | - |
| 4 | `PlaylistManager` | 44 | - | - | - | - |

Thresholds: cyclomatic complexity under 9, nesting depth under 4.

## 6. Steps

Work **one method at a time, in the order above**. After each method run the verification in
section 7. Do not batch several methods into one change.

### Step 1: `CreatePlaylist` (line 80)

- **Recipe G (guard clauses)** - nesting is 4, target is under 4.
- **Recipe E (extract function)** - 2 bumps; each bump is a missing method.
- **Recipe P (named predicate)** - 2 complex conditional expression(s).
- **Then, while Complex Method remains** (cyclomatic complexity 20): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(PlaylistManager): simplify CreatePlaylist`

### Step 2: `SavePlaylistFile` (line 364)

- **Recipe E (extract function)** - 5 bumps; each bump is a missing method.
- **Then, while Complex Method remains** (cyclomatic complexity 28): Recipes G, E, P as they apply, one recipe per commit.

Commit message: `refactor(PlaylistManager): simplify SavePlaylistFile`

### Step 3: `AddToPlaylistInternal` (line 216)

- *Excess Number of Function Arguments* (5 arguments) - **Recipe CX (context struct)** applies to a block that needs more than four values from this method, **Recipe PO (parameter object)** to the method's own parameters when it is private (or public outside the plugin packages, as the recipe says); any other signature stays frozen.

Commit message: `refactor(PlaylistManager): simplify AddToPlaylistInternal`

### Step 4: `PlaylistManager` (line 44)

- *Constructor Over-Injection* - **no recipe in the playbook.** Leave it and report it.

Commit message: `refactor(PlaylistManager): simplify PlaylistManager`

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
python tools/refactor_guard.py Emby.Server.Implementations/Playlists/PlaylistManager.cs
```

A `FAIL` here means a literal disappeared or changed value - that is not a legal refactor.
Revert immediately. A `WARN` about *added* literals is normally fine. For Recipe D add
`--dedup`; for Recipe S add `--together` and list the original file and the new ones.

**4 - the metric improved.**

```bash
python tools/codehealth_check.py Emby.Server.Implementations/Playlists/PlaylistManager.cs
```

- `UP`, build passed, tests passed, guard passed: commit and continue.
- `WORSE`, `FLAT` or `DOWN`: revert that step with `git checkout -- Emby.Server.Implementations/Playlists/PlaylistManager.cs` and move to the next method.
- Tests or guard **failed**: revert that step, no exceptions.

## 8. Definition of done

- [ ] `python tools/codehealth_check.py` reports 10.00, or every remaining smell is one the playbook has no recipe for and is listed in the report
- [ ] `dotnet build Jellyfin.sln` succeeds with no new warnings
- [ ] `dotnet test tests/Jellyfin.Server.Integration.Tests --no-build` passes (the full suite runs once per lane batch, not per task)
- [ ] `python tools/refactor_guard.py --base <start commit> --together Emby.Server.Implementations/Playlists/PlaylistManager.cs <any files split off it>` reports no removed literals
- [ ] Each commit covers one method and uses the message format above
- [ ] Nothing in `tests/` changed: `git diff --stat <start commit> -- tests` is empty

## 9. Report back

Reply with exactly this, filled in:

```
Task: R7-036 (Emby.Server.Implementations/Playlists/PlaylistManager.cs)
Baseline score: 6.40
Final score:    <x.xx>
Steps completed: <n> of 4
Steps reverted:  <n>   (list which, and why)
Smells left without a recipe: <list, or NONE>
Build: PASS / FAIL
Tests: PASS / FAIL
Commits: <sha list>
Unsure about: <free text, or NONE>
```

## Report (filled in)

```
Task: R7-036 (Emby.Server.Implementations/Playlists/PlaylistManager.cs)
Baseline score: 6.40
Final score:    9.38 (one file, no split)
Steps completed: 3 of 4 (steps 1-3; step 4 has no recipe)
Steps reverted:  extract .wpl+.zpl+.m3u+.pls (WORSE, new Code Duplication); extract .zpl on top (DOWN 7.54 -> 7.33, Code Duplication);
                 XL tail from .zpl (DOWN 7.61 -> 7.33, Code Duplication); PO group PlaylistFileTarget (FLAT 9.38);
                 PO group + ItemPathParts/RelativePathParts (FLAT 9.38)
Smells left without a recipe: Constructor Over-Injection (7 args, frozen public ctor); Primitive Obsession (primitives sit in frozen public IPlaylistManager methods; PO on the private ones was FLAT)
Build: PASS (Emby.Server.Implementations project; Jellyfin.sln not built whole; integration test project built)
Tests: PASS (Jellyfin.Server.Implementations.Tests 1102 passed each step; acceptance classes PlaylistFile, PlaylistSharing, QueryWildcards, PlaylistOwnerMigration, SavedListFiles, ControllerFlow all green after commit 8; full integration suite not run)
Commits: 4e71361aaa a96e20ceca 30a704b883 548924c7ea 66ab1e968d 9f92d402e5 b01250b375 25d3e59074 (+ this report commit)
Unsure about: mutation net only fair; acceptance run once, after commit 8, not after commit 4.
```

Scores: 6.40 -> 7.31 (E+D .m3u/.pls) -> 7.54 (E .wpl) -> 7.61 (XL) -> 7.89 (E SetMediaTypeFromItems) -> 8.54 (E SetMediaTypeFromItem) -> 8.81 (P) -> 9.09 (PO PlaylistItemIds) -> 9.38 (E SetZplEntryArtists).
Recipes used: E, D, XL, P, PO. Candidate new recipe: none certain; the blocker is that near-duplicate
extracted methods (.wpl/.zpl/.m3u entry loops, differing in several types and property names) raise Code Duplication,
so the .zpl loop stays inline in SavePlaylistFile (now below cc 9 after the artists extraction).
