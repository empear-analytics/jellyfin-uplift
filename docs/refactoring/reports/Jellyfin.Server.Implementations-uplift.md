# Jellyfin.Server.Implementations uplift (lane `Jellyfin.Server.Implementations`)

One branch, one PR: `BaseItemRepository.TranslateQuery.cs` (the worst hotspot, task R7-004) and the rest
of the lane `Jellyfin.Server.Implementations`, refactored with the closed catalogue of
[`PLAYBOOK.md`](../PLAYBOOK.md). Every commit is one recipe on one method and was verified before it was
committed (see "Evidence").

## Result

The table at the end lists the Code Health of every file of the lane before (master) and after. In short:

* `BaseItemRepository.TranslateQuery.cs` went to **10.00**, and so did most of the partial files that the
  recipe S split produced (`LibraryFilters`, `MetadataFilters`, `ItemDataFilters`, `UserDataFilters`,
  `ProviderFilters`, `RatingFilters`, `MetadataSections`, `ChapterPredicates`, `ExtraFilters`,
  `ThemeFilters`, `OwnershipPredicates`).
* `NextUpService`, `ItemCountBuilder`, `BaseItemRepository.cs`, `TaskCompletedLogger` and `StorageHelper`
  went to **10.00**.
* The big services went up by one to three points each (`ItemPersistenceService`, `TrickplayManager`,
  `UserManager`, `BackupService`, `BaseItemRepository.Querying`, `PeopleRepository`, ...), and no file got
  worse.

The lane is **not** at 10.00 everywhere. What is left has no recipe in the playbook (see "Residual smells").

## Evidence

Per commit (the scripts of the campaign, run in WSL because Smart App Control blocks an analyzer on the
Windows host):

1. `tools/refactor_guard.py --together` over every file of the step: pass.
2. `dotnet build Jellyfin.sln`: 0 errors.
3. `Jellyfin.Server.Implementations.Tests`: 1107 passed, 12 skipped (the same numbers as on master).
4. CodeScene verdict through `tools/codehealth_check.py`: **UP**. A step that scored FLAT, DOWN or WORSE was
   reverted. FLAT steps that only score UP together were committed together, with a commit message that
   says so. Nothing under `tests/` was touched.

Over the whole branch:

* **Golden SQL harness** (kept outside the repository): 298 `InternalItemsQuery` cases, each translated by
  the original `TranslateQuery` (master, 9d29c56df0) and by the refactored one, and the SQL that Entity
  Framework prints compared. Result at the tip: `cases=298 identical=298 differing=0 exceptions=0` once the
  parameter references are inlined. The raw text differs only in the names of the EF closure parameters and
  in how `now` and `userId` are split into parameters, which does not change a statement.
* Full clean build (`dotnet build Jellyfin.sln --no-incremental`): 0 errors, 211 warnings.
* Full test suite: everything passes except two `Jellyfin.Server.Tests.ParseNetworkTests.TestNetworks`
  cases that resolve `localhost`; they fail the same way on unchanged master inside WSL (environment).

## Recipes used, and four forms that go beyond the playbook

Recipes E (rules 3, 5, 6, 7, 9, 10, 11, 12, 13), G, P, D and S of the playbook, applied as written. The
forms below are mechanical like the recipes but are not spelled out in it, so a reviewer should look at them:

1. **EF predicate builder.** The lambda of a `baseQuery.Where(...)` is moved verbatim into a
   `private static Expression<Func<..>> BuildX(...)` and the call site becomes `Where(BuildX(...))`. The
   expression tree is the same, which the golden harness confirms.
2. **Void tail.** The tail of an `if / else if` chain, whose branches only change objects that are passed in,
   becomes `else { Helper(...); }` and the first moved `else if` becomes `if` (rule 13 without a value).
3. **Local-function promotion.** A local function that captured nothing but parameters becomes a `private`
   method that takes them (used in `BackupService`; only kept where the step scored UP).
4. **Context struct plumbing** (`NextUpService`): `NextUpScope` and `NextUpMatches` are `private readonly record
   struct`s at the end of the class, built once, and read as `scope.X` / `matches.X` in the moved code (rule 12).

One deviation to look at: in `NextUpService.GetNextUpEpisodesBatch` the two declarations `var nextEpisodeIds =
new HashSet<Guid>(); var seriesNextIdMap = new Dictionary<string, Guid>();` were hoisted above the block of
unplayed candidates so that the helper could receive and fill them. They have no side effects and nothing
between the old and the new place reads them.

Moved text is verbatim except for renames of variables that are passed in (named in the commit message), and
`await` is kept together with its `ConfigureAwait(false)`. Public and protected signatures are unchanged and
every new member is `private`.

## Where the tests do not reach

Be most careful with these files; the tests are thin, and the golden harness only covers `TranslateQuery`:

* `TrickplayManager` has one test (`DeleteTrickplayDataAsync`); the moves between media and local folders and
  the refresh logic are verified by the guard and by review only.
* `OrderMapper` and `BaseItemRepository.QueryBuilding` (ordering): covered by the repository tests and
  by the golden cases that sort, not by dedicated mapping tests.
* `UserManager.AuthenticateUser`, `AuthorizationContext`, `BackupService` and `ItemPersistenceService`
  (`UpdateOrInsertItems`) are covered by the integration tests only in their main paths.

## Residual smells without a recipe

* `ResolutionFilters.ApplyResolutionFilters` (cc 61): a flat sequence of range conditions over several
  parameters; no extraction keeps a helper under four parameters without a parameter object that the playbook
  does not allow for a tree of predicates.
* `TrackPredicates` (two cc 9 lambda builders), `TrackFilters.ApplyAudioLanguageFilter` (cc 9),
  `ItemSections.ApplyIncludeInheritedTagFilter` (cc 12), `StructureFilters.ApplyExcludedItemTypeFilters`
  (a bump that cannot be split without a DOWN step).
* *Constructor Over-Injection* and *Primitive Obsession* (`TrickplayManager`, `BackupService`, `UserManager`,
  `DisplayPreferencesManager`, ...): no master recipe applies.
* Methods whose locals have an anonymous type (`ItemCountService.GetItemCounts`, the analysis loop of
  `GetLatestTvShowItems`): a helper cannot name the type.
* *Overall Code Complexity* of the big files that already have the maximum number of functions per file.
* Several steps were tried and reverted because CodeScene scored them FLAT or DOWN; they are not in the history.

## Code Health per file

Master (9d29c56df0) against the tip of this branch, measured with the CodeScene MCP server through
`tools/codehealth_check.py`. Files that were already 10.00 and stay so are left out; `new` is a partial file created by
a recipe S split or by a helper extraction.

| File | Before | After |
|---|---|---|
| `Item/BaseItemRepository.TranslateQuery.cs` | 3.39 | 10.00 |
| `Trickplay/TrickplayManager.cs` | 5.35 | 6.74 |
| `Item/ItemPersistenceService.cs` | 5.40 | 8.94 |
| `FullSystemBackup/BackupService.cs` | 6.22 | 8.68 |
| `Item/BaseItemRepository.Querying.cs` | 6.74 | 7.06 |
| `Users/UserManager.cs` | 6.82 | 7.72 |
| `Item/BaseItemRepository.QueryBuilding.cs` | 7.40 | 8.45 |
| `Item/BaseItemMapper.cs` | 7.49 | 8.81 |
| `Item/ItemCountService.cs` | 7.53 | 7.65 |
| `Item/OrderMapper.cs` | 7.72 | 9.13 |
| `Item/NextUpService.cs` | 7.80 | 10.00 |
| `Item/PeopleRepository.cs` | 8.08 | 8.29 |
| `Security/AuthorizationContext.cs` | 8.08 | 8.22 |
| `Item/BaseItemRepository.ByName.cs` | 8.40 | 8.66 |
| `Activity/ActivityManager.cs` | 8.60 | 8.94 |
| `MediaSegments/MediaSegmentManager.cs` | 8.74 | 8.82 |
| `Devices/DeviceManager.cs` | 9.38 | 9.38 |
| `Events/Consumers/Library/LyricDownloadFailureLogger.cs` | 9.53 | 9.84 |
| `Events/Consumers/Library/SubtitleDownloadFailureLogger.cs` | 9.53 | 9.84 |
| `Extensions/ServiceCollectionExtensions.cs` | 9.53 | 9.84 |
| `Item/MediaStreamRepository.cs` | 9.57 | 9.57 |
| `Item/ItemCountBuilder.cs` | 9.63 | 10.00 |
| `Item/BaseItemRepository.cs` | 9.66 | 10.00 |
| `Events/Consumers/System/TaskCompletedLogger.cs` | 9.68 | 10.00 |
| `StorageHelpers/StorageHelper.cs` | 9.68 | 10.00 |
| `Users/DisplayPreferencesManager.cs` | 9.68 | 9.68 |
| `Activity/ActivityManager.Filters.cs` | new | 10.00 |
| `Item/BaseItemMapper.ToDto.cs` | new | 9.68 |
| `Item/BaseItemMapper.ToEntity.cs` | new | 9.68 |
| `Item/BaseItemRepository.ChapterPredicates.cs` | new | 10.00 |
| `Item/BaseItemRepository.ExtraFilters.cs` | new | 10.00 |
| `Item/BaseItemRepository.ItemByNameFilters.cs` | new | 10.00 |
| `Item/BaseItemRepository.ItemDataFilters.cs` | new | 10.00 |
| `Item/BaseItemRepository.ItemSections.cs` | new | 9.66 |
| `Item/BaseItemRepository.LibraryFilters.cs` | new | 10.00 |
| `Item/BaseItemRepository.MetadataFilters.cs` | new | 10.00 |
| `Item/BaseItemRepository.MetadataSections.cs` | new | 10.00 |
| `Item/BaseItemRepository.NavigationIncludes.cs` | new | 10.00 |
| `Item/BaseItemRepository.OrderingSteps.cs` | new | 10.00 |
| `Item/BaseItemRepository.OwnershipPredicates.cs` | new | 10.00 |
| `Item/BaseItemRepository.PresencePredicates.cs` | new | 10.00 |
| `Item/BaseItemRepository.ProviderFilters.cs` | new | 10.00 |
| `Item/BaseItemRepository.RatingFilters.cs` | new | 10.00 |
| `Item/BaseItemRepository.ResolutionFilters.cs` | new | 8.41 |
| `Item/BaseItemRepository.ResumableFilters.cs` | new | 9.68 |
| `Item/BaseItemRepository.StructureFilters.cs` | new | 9.84 |
| `Item/BaseItemRepository.TagRestrictions.cs` | new | 9.68 |
| `Item/BaseItemRepository.ThemeFilters.cs` | new | 10.00 |
| `Item/BaseItemRepository.TrackFilters.cs` | new | 9.68 |
| `Item/BaseItemRepository.TrackPredicates.cs` | new | 9.50 |
| `Item/BaseItemRepository.UserDataFilters.cs` | new | 10.00 |
| `Item/ItemPersistenceService.Links.cs` | new | 9.12 |
| `Item/ItemPersistenceService.Storage.cs` | new | 10.00 |
| `Item/ItemPersistenceService.Versions.cs` | new | 8.95 |
| `Item/NextUpService.Candidates.cs` | new | 9.60 |
| `Item/NextUpService.Lookups.cs` | new | 9.53 |
| `Item/NextUpService.ResultParts.cs` | new | 10.00 |
| `Item/NextUpService.Results.cs` | new | 10.00 |
| `Item/OrderMapper.Fields.cs` | new | 8.16 |
| `MediaSegments/MediaSegmentManager.Providers.cs` | new | 10.00 |
| `Trickplay/TrickplayManager.Discovery.cs` | new | 10.00 |
| `Trickplay/TrickplayManager.Movement.cs` | new | 10.00 |
| `Trickplay/TrickplayManager.Predicates.cs` | new | 10.00 |
| `Trickplay/TrickplayManager.Refresh.cs` | new | 10.00 |

## Merge with master (2026-12-22)

Master took the server-scope batches (#26 to #45) after this branch was cut, and 20 files in this lane conflicted:
`ActivityManager`, `LyricDownloadFailureLogger`, `SubtitleDownloadFailureLogger`, `ServiceCollectionExtensions`,
`BackupService`, `BaseItemMapper` (three files), `ItemCountBuilder`, `ItemCountService`, `ItemPersistenceService`,
`NextUpService` (three files), `PeopleRepository`, `MediaSegmentManager`, `AuthorizationContext`, `StorageHelper`,
`TrickplayManager` and `UserManager`. In each of them master already carries a tested refactoring, so master's version
was kept and this branch's version of those files was dropped, together with the partial files this branch had added
for the same classes (`ActivityManager.Filters`, `ItemPersistenceService.Links/Storage/Versions`,
`NextUpService.Lookups/ResultParts`, `MediaSegmentManager.Providers`, `TrickplayManager.Discovery/Movement/Predicates/Refresh`),
which would have declared the same members twice.

What this PR now changes against master is the `BaseItemRepository` family (`TranslateQuery` and its split-off filter
files) and `OrderMapper`. Master has not touched those files since the branch point, so the golden SQL result above
applies unchanged. The per-file figures and the "please look at" items for the dropped files no longer apply to this PR.
After the merge: `dotnet build Jellyfin.sln` 0 errors, `Jellyfin.Server.Implementations.Tests` 1102 passed, 17 skipped;
nothing under `tests/` differs from master.


## Finishing pass: BaseItemRepository TrackPredicates, ItemSections, ResumableFilters, TagRestrictions, TrackFilters

Every file was at 9.50 to 9.68 with a single Complex Method finding (no frozen signature involved); all five are now 10.00.

| File | Before | After | Commit step |
|---|---|---|---|
| `BaseItemRepository.TagRestrictions.cs` | 9.68 | 10.00 | P: inherited-tag lambda into `BuildIncludedInheritedTagPredicate` (new `TagRestrictions.Predicates.cs`, 10.00) |
| `BaseItemRepository.ItemSections.cs` | 9.66 | 10.00 | D: reuses `BuildIncludedInheritedTagPredicate` and ORs in the playlist-owner term |
| `BaseItemRepository.ResumableFilters.cs` | 9.68 | 10.00 | P: lambda into `BuildLatestPlayedVersionPredicate` + `BuildNoNewerSiblingPredicate` (new `ResumableFilters.Predicates.cs`, 10.00) |
| `BaseItemRepository.TrackFilters.cs` | 9.68 | 10.00 | P + S: `BuildAudioLanguagePredicate` (new `TrackFilters.AudioPredicates.cs`, 10.00); audio/subtitle language filters moved to `TrackFilters.Language.cs` (10.00) |
| `BaseItemRepository.TrackPredicates.cs` | 9.50 | 10.00 | P: folder branch into `BuildFolderWithoutTrackPredicate`, combined with `Or` |

Notes:

- Two steps combine predicates with the `Or` extension, which uses `Expression.Invoke`, so the expression tree is not
  character-identical to the old single lambda (EF inlines the invocation; the three-valued logic and term order are
  the same). The query acceptance classes are the check for this.
- Shrinking `ApplyAudioLanguageFilter` alone scored DOWN (9.68 to 9.09, Code Duplication against its five siblings);
  moving it with `ApplySubtitleLanguageFilter` into its own file was the way out.
- A first try that kept the whole resume lambda in one helper only moved the finding (new file 9.68); splitting it
  with `Or` into two helpers reached 10.00.
- Remaining smells: none in these files or the new ones.
- Checks: build 0 warnings 0 errors and `Jellyfin.Server.Implementations.Tests` 1102 passed / 17 skipped after every
  step; guard passed (`--dedup` / `--together` where the recipe asks). The 22 query acceptance classes ran after the
  third commit (UserView failed once under load, passed alone) and again at the end (all 22 passed).
