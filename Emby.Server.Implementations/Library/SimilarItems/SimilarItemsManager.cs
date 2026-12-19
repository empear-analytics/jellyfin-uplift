using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using Jellyfin.Extensions.Json;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Querying;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Emby.Server.Implementations.Library.SimilarItems;

/// <summary>
/// Manages similar items providers and orchestrates similar items operations.
/// </summary>
public class SimilarItemsManager : ISimilarItemsManager
{
    private readonly ILogger<SimilarItemsManager> _logger;
    private readonly IServerApplicationPaths _appPaths;
    private readonly ILibraryManager _libraryManager;
    private readonly IFileSystem _fileSystem;
    private readonly IServerConfigurationManager _serverConfigurationManager;
    private readonly IDbContextFactory<JellyfinDbContext> _dbProvider;
    private readonly IItemQueryHelpers _queryHelpers;
    private ISimilarItemsProvider[] _similarItemsProviders = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="SimilarItemsManager"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="appPaths">The server application paths.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="serverConfigurationManager">The server configuration manager.</param>
    /// <param name="dbProvider">The database context factory.</param>
    /// <param name="queryHelpers">The shared item query helpers.</param>
    public SimilarItemsManager(
        ILogger<SimilarItemsManager> logger,
        IServerApplicationPaths appPaths,
        ILibraryManager libraryManager,
        IFileSystem fileSystem,
        IServerConfigurationManager serverConfigurationManager,
        IDbContextFactory<JellyfinDbContext> dbProvider,
        IItemQueryHelpers queryHelpers)
    {
        _logger = logger;
        _appPaths = appPaths;
        _libraryManager = libraryManager;
        _fileSystem = fileSystem;
        _serverConfigurationManager = serverConfigurationManager;
        _dbProvider = dbProvider;
        _queryHelpers = queryHelpers;
    }

    /// <inheritdoc/>
    public void AddParts(IEnumerable<ISimilarItemsProvider> providers)
    {
        _similarItemsProviders = providers.ToArray();
    }

    /// <inheritdoc/>
    public IReadOnlyList<ISimilarItemsProvider> GetSimilarItemsProviders<T>()
        where T : BaseItem
    {
        var itemType = typeof(T);
        return _similarItemsProviders
            .Where(p => (p is ILocalSimilarItemsProvider local && local.Supports(itemType))
                || (p is IRemoteSimilarItemsProvider remote && remote.Supports(itemType)))
            .ToList();
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<BaseItem>> GetSimilarItemsAsync(
        BaseItem item,
        IReadOnlyList<Guid> excludeArtistIds,
        User? user,
        DtoOptions dtoOptions,
        int? limit,
        LibraryOptions? libraryOptions,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(excludeArtistIds);

        var itemType = item.GetType();
        var requestedLimit = limit ?? 50;
        var itemKind = item.GetBaseItemKind();

        EnsureProviderIdsField(dtoOptions);

        var orderedProviders = GetOrderedProviders(itemType, libraryOptions);

        var allResults = new List<(BaseItem Item, float Score)>();
        var excludeIds = new HashSet<Guid> { item.Id };
        var excludeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { item.GetPresentationUniqueKey() };
        var searchContext = new SimilarSearchContext(item, itemType, itemKind, user, dtoOptions, requestedLimit, excludeArtistIds, excludeIds, excludeKeys, allResults, cancellationToken);
        foreach (var (providerOrder, provider) in orderedProviders.Index())
        {
            if (IsSearchFinished(allResults, requestedLimit, cancellationToken))
            {
                break;
            }

            try
            {
                if (await AddProviderResultsAsync(provider, providerOrder, searchContext).ConfigureAwait(false))
                {
                    continue;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Similar items provider {ProviderName} failed for item {ItemId}", provider.Name, item.Id);
            }
        }

        var ordered = allResults
            .OrderByDescending(x => x.Score)
            .Select(x => x.Item)
            .Take(requestedLimit)
            .ToList();

        return await FilterByLibraryAccessAsync(ordered, user, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsSearchFinished(List<(BaseItem Item, float Score)> allResults, int requestedLimit, CancellationToken cancellationToken)
    {
        return allResults.Count >= requestedLimit || cancellationToken.IsCancellationRequested;
    }

    private static void EnsureProviderIdsField(DtoOptions dtoOptions)
    {
        // Ensure ProviderIds is included in DtoOptions for matching remote provider responses
        if (!dtoOptions.Fields.Contains(ItemFields.ProviderIds))
        {
            dtoOptions.Fields = dtoOptions.Fields.Concat([ItemFields.ProviderIds]).ToArray();
        }
    }

    private List<ISimilarItemsProvider> GetOrderedProviders(Type itemType, LibraryOptions? libraryOptions)
    {
        // Local providers are always enabled. Remote providers must be explicitly enabled.
        var localProviders = _similarItemsProviders
            .OfType<ILocalSimilarItemsProvider>()
            .Where(p => p.Supports(itemType))
            .ToList();
        var remoteProviders = _similarItemsProviders
            .OfType<IRemoteSimilarItemsProvider>()
            .Where(p => p.Supports(itemType));
        var matchingProviders = new List<ISimilarItemsProvider>(localProviders);

        var typeOptions = libraryOptions?.GetTypeOptions(itemType.Name);
        if (typeOptions?.SimilarItemProviders?.Length > 0)
        {
            matchingProviders.AddRange(remoteProviders
                .Where(p => typeOptions.SimilarItemProviders.Contains(p.Name, StringComparer.OrdinalIgnoreCase)));
        }

        var orderConfig = typeOptions?.SimilarItemProviderOrder is { Length: > 0 } order
            ? order
            : typeOptions?.SimilarItemProviders;
        return matchingProviders
            .OrderBy(p => GetConfiguredSimilarProviderOrder(orderConfig, p.Name))
            .ToList();
    }

    private async Task<bool> AddProviderResultsAsync(ISimilarItemsProvider provider, int providerOrder, SimilarSearchContext searchContext)
    {
        if (provider is ILocalSimilarItemsProvider localProvider)
        {
            await AddLocalProviderResultsAsync(localProvider, providerOrder, searchContext).ConfigureAwait(false);
        }
        else if (provider is IRemoteSimilarItemsProvider remoteProvider)
        {
            var cachePath = GetSimilarItemsCachePath(provider.Name, searchContext.ItemType.Name, searchContext.Item.Id);

            var cachedReferences = await TryReadSimilarItemsCacheAsync(cachePath, searchContext.CancellationToken).ConfigureAwait(false);
            if (cachedReferences is not null)
            {
                var resolvedItems = ResolveRemoteReferences(cachedReferences, providerOrder, searchContext.User, searchContext.DtoOptions, searchContext.ItemKind, searchContext.ExcludeIds, searchContext.ExcludeKeys);
                searchContext.AllResults.AddRange(resolvedItems);
                return true;
            }

            var remoteCall = new RemoteProviderCall(provider, remoteProvider, providerOrder, cachePath);
            await FetchRemoteProviderResultsAsync(remoteCall, searchContext).ConfigureAwait(false);
        }

        return false;
    }

    private async Task AddLocalProviderResultsAsync(ILocalSimilarItemsProvider localProvider, int providerOrder, SimilarSearchContext context)
    {
        var query = new SimilarItemsQuery
        {
            User = context.User,
            Limit = context.RequestedLimit - context.AllResults.Count,
            DtoOptions = context.DtoOptions,
            ExcludeItemIds = [.. context.ExcludeIds],
            ExcludeArtistIds = context.ExcludeArtistIds
        };

        var items = await localProvider.GetSimilarItemsAsync(context.Item, query, context.CancellationToken).ConfigureAwait(false);

        foreach (var (position, resultItem) in items.Index())
        {
            var isNewId = context.ExcludeIds.Add(resultItem.Id);
            var isNewKey = context.ExcludeKeys.Add(resultItem.GetPresentationUniqueKey());
            if (isNewId && isNewKey)
            {
                var score = CalculateScore(null, providerOrder, position);
                context.AllResults.Add((resultItem, score));
            }
        }
    }

    private async Task FetchRemoteProviderResultsAsync(RemoteProviderCall call, SimilarSearchContext context)
    {
        var query = new SimilarItemsQuery
        {
            User = context.User,
            Limit = context.RequestedLimit - context.AllResults.Count,
            DtoOptions = context.DtoOptions,
            ExcludeItemIds = [.. context.ExcludeIds],
            ExcludeArtistIds = context.ExcludeArtistIds
        };

        // Collect references in batches and resolve against local library.
        // Stop fetching once we have enough resolved local items.
        const int BatchSize = 20;
        const int MaxRemoteReferenceFetchLimit = 500;
        var remaining = context.RequestedLimit - context.AllResults.Count;
        var collectedReferences = new List<SimilarItemReference>();
        var pendingBatch = new List<SimilarItemReference>();

        await foreach (var reference in call.RemoteProvider.GetSimilarItemsAsync(context.Item, query, context.CancellationToken).ConfigureAwait(false))
        {
            collectedReferences.Add(reference);
            pendingBatch.Add(reference);

            if (pendingBatch.Count >= BatchSize)
            {
                var resolvedItems = ResolveRemoteReferences(pendingBatch, call.ProviderOrder, context.User, context.DtoOptions, context.ItemKind, context.ExcludeIds, context.ExcludeKeys);
                context.AllResults.AddRange(resolvedItems);
                remaining -= resolvedItems.Count;
                pendingBatch.Clear();

                if (remaining <= 0 || collectedReferences.Count >= MaxRemoteReferenceFetchLimit)
                {
                    break;
                }
            }
        }

        // Resolve any remaining references in the last partial batch
        if (pendingBatch.Count > 0)
        {
            var resolvedItems = ResolveRemoteReferences(pendingBatch, call.ProviderOrder, context.User, context.DtoOptions, context.ItemKind, context.ExcludeIds, context.ExcludeKeys);
            context.AllResults.AddRange(resolvedItems);
        }

        if (collectedReferences.Count > 0 && call.Provider.CacheDuration is not null)
        {
            await SaveSimilarItemsCacheAsync(call.CachePath, collectedReferences, call.Provider.CacheDuration.Value, context.CancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<BaseItem>> FilterByLibraryAccessAsync(
        IReadOnlyList<BaseItem> candidates,
        User? user,
        CancellationToken cancellationToken)
    {
        if (candidates.Count == 0 || user is null)
        {
            return candidates;
        }

        var accessFilter = SimilarItemsAccessFilter.Build(user, _libraryManager);

        // No accessible libraries means nothing to compare against, and an empty TopParentIds set
        // would disable the filter rather than reject everything.
        if (accessFilter.TopParentIds.Length == 0)
        {
            return candidates;
        }

        Guid[] candidateIds = [.. candidates.Select(c => c.Id)];

        var dbContext = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (dbContext.ConfigureAwait(false))
        {
            var baseQuery = dbContext.BaseItems
                .AsNoTracking()
                .WhereOneOrMany(candidateIds, e => e.Id);

            baseQuery = _queryHelpers.ApplyAccessFiltering(dbContext, baseQuery, accessFilter);

            var allowedCount = await baseQuery.CountAsync(cancellationToken).ConfigureAwait(false);
            if (allowedCount == candidates.Count)
            {
                return candidates;
            }

            var allowedIds = await baseQuery
                .Select(e => e.Id)
                .ToHashSetAsync(cancellationToken)
                .ConfigureAwait(false);

            var filtered = candidates.Where(c => allowedIds.Contains(c.Id)).ToList();
            _logger.LogDebug(
                "Dropped {Dropped} of {Total} similar-item candidates due to user access filtering",
                candidates.Count - filtered.Count,
                candidates.Count);

            return filtered;
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<SimilarItemsRecommendation>> GetMovieRecommendationsAsync(
        User? user,
        Guid parentId,
        int categoryLimit,
        int itemLimit,
        DtoOptions dtoOptions,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dtoOptions);

        var recentlyPlayedMovies = GetRecentlyPlayedMovies(user, parentId, dtoOptions);

        var itemTypes = GetSuggestionItemTypes();

        var likedMovies = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = itemTypes.ToArray(),
            IsMovie = true,
            OrderBy = [(ItemSortBy.Random, SortOrder.Descending)],
            Limit = 10,
            IsFavoriteOrLiked = true,
            ExcludeItemIds = recentlyPlayedMovies.Select(i => i.Id).ToArray(),
            EnableGroupByMetadataKey = true,
            ParentId = parentId,
            Recursive = true,
            DtoOptions = dtoOptions
        });

        var mostRecentMovies = recentlyPlayedMovies.Take(Math.Min(recentlyPlayedMovies.Count, 6)).ToList();
        var recentDirectors = GetPeopleNames(mostRecentMovies, [PersonType.Director]);
        var recentActors = GetPeopleNames(mostRecentMovies, [PersonType.Actor, PersonType.GuestStar]);

        // Cap baseline items to categoryLimit - the round-robin can't use more categories than that.
        var recentlyPlayedBaseline = CapToCategoryLimit(recentlyPlayedMovies, categoryLimit);
        var likedBaseline = CapToCategoryLimit(likedMovies, categoryLimit);

        var batchQuery = CreateBatchQuery(user, itemLimit, dtoOptions);

        var similarToRecentlyPlayed = await GetSimilarItemsRecommendationsAsync(
            recentlyPlayedBaseline,
            RecommendationType.SimilarToRecentlyPlayed,
            batchQuery,
            cancellationToken).ConfigureAwait(false);

        var similarToLiked = await GetSimilarItemsRecommendationsAsync(
            likedBaseline,
            RecommendationType.SimilarToLikedItem,
            batchQuery,
            cancellationToken).ConfigureAwait(false);

        var hasDirectorFromRecentlyPlayed = GetPersonRecommendations(user, recentDirectors, itemLimit, dtoOptions, RecommendationType.HasDirectorFromRecentlyPlayed, itemTypes);
        var hasActorFromRecentlyPlayed = GetPersonRecommendations(user, recentActors, itemLimit, dtoOptions, RecommendationType.HasActorFromRecentlyPlayed, itemTypes);

        var categoryTypes = BuildCategoryEnumerators(similarToRecentlyPlayed, similarToLiked, hasDirectorFromRecentlyPlayed, hasActorFromRecentlyPlayed);

        var categories = new List<SimilarItemsRecommendation>();
        while (categories.Count < categoryLimit)
        {
            var allEmpty = true;
            foreach (var category in categoryTypes)
            {
                if (!category.MoveNext())
                {
                    continue;
                }

                categories.Add(category.Current);
                allEmpty = false;

                if (categories.Count >= categoryLimit)
                {
                    break;
                }
            }

            if (allEmpty)
            {
                break;
            }
        }

        return [.. categories.OrderBy(i => i.RecommendationType)];
    }

    private List<BaseItemKind> GetSuggestionItemTypes()
    {
        var itemTypes = new List<BaseItemKind> { BaseItemKind.Movie };
        if (_serverConfigurationManager.Configuration.EnableExternalContentInSuggestions)
        {
            itemTypes.Add(BaseItemKind.Trailer);
            itemTypes.Add(BaseItemKind.LiveTvProgram);
        }

        return itemTypes;
    }

    private IReadOnlyList<BaseItem> GetRecentlyPlayedMovies(User? user, Guid parentId, DtoOptions dtoOptions)
    {
        return _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Movie],
            OrderBy = [(ItemSortBy.DatePlayed, SortOrder.Descending), (ItemSortBy.Random, SortOrder.Descending)],
            Limit = 7,
            ParentId = parentId,
            Recursive = true,
            IsPlayed = true,
            EnableGroupByMetadataKey = true,
            DtoOptions = dtoOptions
        });
    }

    private static IReadOnlyList<BaseItem> CapToCategoryLimit(IReadOnlyList<BaseItem> items, int categoryLimit)
    {
        return items.Count > categoryLimit
            ? items.Take(categoryLimit).ToList()
            : items;
    }

    private static SimilarItemsQuery CreateBatchQuery(User? user, int itemLimit, DtoOptions dtoOptions)
    {
        return new SimilarItemsQuery
        {
            User = user,
            Limit = itemLimit,
            DtoOptions = dtoOptions
        };
    }

    private static List<IEnumerator<SimilarItemsRecommendation>> BuildCategoryEnumerators(IReadOnlyList<SimilarItemsRecommendation> similarToRecentlyPlayed, IReadOnlyList<SimilarItemsRecommendation> similarToLiked, IEnumerable<SimilarItemsRecommendation> hasDirectorFromRecentlyPlayed, IEnumerable<SimilarItemsRecommendation> hasActorFromRecentlyPlayed)
    {
        // Use a single enumerator per list, listed twice so MoveNext advances it
        // twice per round-robin pass (giving these categories double weight).
        // IMPORTANT: Declare as IEnumerator<T> to box the List<T>.Enumerator struct once;
        // using var would box separately per list insertion, creating independent copies.
        IEnumerator<SimilarItemsRecommendation> similarToRecentlyPlayedEnum = similarToRecentlyPlayed.GetEnumerator();
        IEnumerator<SimilarItemsRecommendation> similarToLikedEnum = similarToLiked.GetEnumerator();

        return new List<IEnumerator<SimilarItemsRecommendation>>
        {
            similarToRecentlyPlayedEnum,
            similarToRecentlyPlayedEnum,
            similarToLikedEnum,
            similarToLikedEnum,
            hasDirectorFromRecentlyPlayed.GetEnumerator(),
            hasActorFromRecentlyPlayed.GetEnumerator()
        };
    }

    private async Task<IReadOnlyList<SimilarItemsRecommendation>> GetSimilarItemsRecommendationsAsync(
        IReadOnlyList<BaseItem> baselineItems,
        RecommendationType recommendationType,
        SimilarItemsQuery query,
        CancellationToken cancellationToken)
    {
        var batchProvider = _similarItemsProviders
            .OfType<IBatchLocalSimilarItemsProvider>()
            .FirstOrDefault();

        if (batchProvider is null || baselineItems.Count == 0)
        {
            return [];
        }

        var batchResults = await batchProvider.GetBatchSimilarItemsAsync(baselineItems, query, cancellationToken).ConfigureAwait(false);

        // Filter once across every category rather than per baseline, so a batch provider costs one
        // access query no matter how many categories it produced.
        var allItems = batchResults.Values.SelectMany(items => items).DistinctBy(item => item.Id).ToList();
        var allowed = await FilterByLibraryAccessAsync(allItems, query.User, cancellationToken).ConfigureAwait(false);

        HashSet<Guid>? allowedIds = allowed.Count == allItems.Count
            ? null
            : [.. allowed.Select(item => item.Id)];

        return BuildRecommendations(baselineItems, batchResults, allowedIds, recommendationType);
    }

    private static List<SimilarItemsRecommendation> BuildRecommendations(IReadOnlyList<BaseItem> baselineItems, Dictionary<Guid, IReadOnlyList<BaseItem>> batchResults, HashSet<Guid>? allowedIds, RecommendationType recommendationType)
    {
        var recommendations = new List<SimilarItemsRecommendation>(baselineItems.Count);
        foreach (var baseline in baselineItems)
        {
            if (!batchResults.TryGetValue(baseline.Id, out var similar) || similar.Count == 0)
            {
                continue;
            }

            var result = FilterToAllowedIds(allowedIds, new AllowedSimilarItems(similar, false));
            similar = result.Similar;
            if (result.Skipped)
            {
                continue;
            }

            recommendations.Add(new SimilarItemsRecommendation
            {
                BaselineItemName = baseline.Name,
                CategoryId = baseline.Id,
                RecommendationType = recommendationType,
                Items = similar
            });
        }

        return recommendations;
    }

    private static AllowedSimilarItems FilterToAllowedIds(HashSet<Guid>? allowedIds, AllowedSimilarItems current)
    {
        var similar = current.Similar;
        if (allowedIds is not null)
        {
            similar = similar.Where(item => allowedIds.Contains(item.Id)).ToList();
            if (similar.Count == 0)
            {
                return new AllowedSimilarItems(similar, true);
            }
        }

        return new AllowedSimilarItems(similar, false);
    }

    private IEnumerable<SimilarItemsRecommendation> GetPersonRecommendations(
        User? user,
        IReadOnlyList<string> names,
        int itemLimit,
        DtoOptions dtoOptions,
        RecommendationType type,
        IReadOnlyList<BaseItemKind> itemTypes)
    {
        var personTypes = type == RecommendationType.HasDirectorFromRecentlyPlayed
            ? [PersonType.Director]
            : Array.Empty<string>();

        foreach (var name in names)
        {
            var items = _libraryManager.GetItemList(new InternalItemsQuery(user)
            {
                Person = name,
                Limit = itemLimit + 2,
                PersonTypes = personTypes,
                IncludeItemTypes = itemTypes.ToArray(),
                IsMovie = true,
                IsPlayed = false,
                EnableGroupByMetadataKey = true,
                DtoOptions = dtoOptions
            })
                .DistinctBy(i => i.GetProviderId(MetadataProvider.Imdb) ?? Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture))
                .Take(itemLimit)
                .ToList();

            if (items.Count > 0)
            {
                yield return new SimilarItemsRecommendation
                {
                    BaselineItemName = name,
                    CategoryId = name.GetMD5(),
                    RecommendationType = type,
                    Items = items
                };
            }
        }
    }

    private IReadOnlyList<string> GetPeopleNames(IReadOnlyList<BaseItem> items, IReadOnlyList<string> personTypes)
    {
        var itemIds = items.Select(i => i.Id).ToArray();
        return _libraryManager.GetPeopleNamesByItems(itemIds, personTypes)
            .Values
            .SelectMany(names => names)
            .Distinct()
            .ToArray();
    }

    private List<(BaseItem Item, float Score)> ResolveRemoteReferences(
        IReadOnlyList<SimilarItemReference> references,
        int providerOrder,
        User? user,
        DtoOptions dtoOptions,
        BaseItemKind itemKind,
        HashSet<Guid> excludeIds,
        HashSet<string> excludeKeys)
    {
        if (references.Count == 0)
        {
            return [];
        }

        var resolvedByKey = new Dictionary<string, (BaseItem Item, float Score)>(StringComparer.OrdinalIgnoreCase);
        var providerLookup = BuildProviderLookup(references);

        var allProviderIds = providerLookup
            .GroupBy(kvp => kvp.Key.ProviderName)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Key.ProviderId).ToArray());

        var query = new InternalItemsQuery(user)
        {
            HasAnyProviderIds = allProviderIds,
            IncludeItemTypes = [itemKind],
            DtoOptions = dtoOptions
        };

        var items = _libraryManager.GetItemList(query);

        var matchContext = new ProviderMatchContext(allProviderIds, providerLookup, resolvedByKey, providerOrder);
        foreach (var item in items)
        {
            if (excludeIds.Contains(item.Id))
            {
                continue;
            }

            var presentationKey = item.GetPresentationUniqueKey();
            if (excludeKeys.Contains(presentationKey))
            {
                continue;
            }

            ResolveBestProviderMatch(item, presentationKey, matchContext);
        }

        foreach (var (key, entry) in resolvedByKey)
        {
            excludeIds.Add(entry.Item.Id);
            excludeKeys.Add(key);
        }

        return [.. resolvedByKey.Values];
    }

    private static void ResolveBestProviderMatch(BaseItem item, string presentationKey, ProviderMatchContext context)
    {
        foreach (var providerName in context.AllProviderIds.Keys)
        {
            if (item.TryGetProviderId(providerName, out var itemProviderId) && context.ProviderLookup.TryGetValue((providerName, itemProviderId), out var matchInfo))
            {
                var score = CalculateScore(matchInfo.Score, context.ProviderOrder, matchInfo.Position);
                if (!context.ResolvedByKey.TryGetValue(presentationKey, out var existing) || existing.Score < score)
                {
                    context.ResolvedByKey[presentationKey] = (item, score);
                }

                break;
            }
        }
    }

    private static Dictionary<(string ProviderName, string ProviderId), (float? Score, int Position)> BuildProviderLookup(IReadOnlyList<SimilarItemReference> references)
    {
        var providerLookup = new Dictionary<(string ProviderName, string ProviderId), (float? Score, int Position)>(StringTupleComparer.Instance);

        foreach (var (position, match) in references.Index())
        {
            var lookupKey = (match.ProviderName, match.ProviderId);
            if (!providerLookup.TryGetValue(lookupKey, out var existing))
            {
                providerLookup[lookupKey] = (match.Score, position);
            }
            else if (IsBetterMatch(match, position, existing))
            {
                providerLookup[lookupKey] = (match.Score, position);
            }
        }

        return providerLookup;
    }

    private static bool IsBetterMatch(SimilarItemReference match, int position, (float? Score, int Position) existing)
    {
        return match.Score > existing.Score || (match.Score == existing.Score && position < existing.Position);
    }

    private static float CalculateScore(float? matchScore, int providerOrder, int position)
    {
        // Use provider-supplied score if available, otherwise derive from position
        var baseScore = matchScore ?? (1.0f - (position * 0.02f));

        // Apply small boost based on provider order (higher priority providers get small bonus)
        var priorityBoost = Math.Max(0, 10 - providerOrder) * 0.005f;

        return Math.Clamp(baseScore + priorityBoost, 0f, 1f);
    }

    private static int GetConfiguredSimilarProviderOrder(string[]? orderConfig, string providerName)
    {
        if (orderConfig is null || orderConfig.Length == 0)
        {
            return int.MaxValue;
        }

        var index = Array.FindIndex(orderConfig, name => string.Equals(name, providerName, StringComparison.OrdinalIgnoreCase));
        return index >= 0 ? index : int.MaxValue;
    }

    private string GetSimilarItemsCachePath(string providerName, string baseItemType, Guid itemId)
    {
        var dataPath = Path.Combine(
            _appPaths.CachePath,
            $"{providerName.ToLowerInvariant()}-similar-{baseItemType.ToLowerInvariant()}");
        return Path.Combine(dataPath, $"{itemId.ToString("N", CultureInfo.InvariantCulture)}.json");
    }

    private async Task<List<SimilarItemReference>?> TryReadSimilarItemsCacheAsync(string cachePath, CancellationToken cancellationToken)
    {
        var fileInfo = _fileSystem.GetFileSystemInfo(cachePath);
        if (!fileInfo.Exists || fileInfo.Length == 0)
        {
            return null;
        }

        try
        {
            var stream = new FileStream(
                cachePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                IODefaults.FileStreamBufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using (stream.ConfigureAwait(false))
            {
                var cache = await JsonSerializer.DeserializeAsync<SimilarItemsCache>(stream, JsonDefaults.Options, cancellationToken).ConfigureAwait(false);
                if (cache?.References is not null && DateTime.UtcNow < cache.ExpiresAt)
                {
                    return cache.References;
                }
            }
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Failed to read similar items cache from {CachePath}", cachePath);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to parse similar items cache from {CachePath}", cachePath);
        }

        return null;
    }

    private async Task SaveSimilarItemsCacheAsync(string cachePath, List<SimilarItemReference> references, TimeSpan cacheDuration, CancellationToken cancellationToken)
    {
        string? tempPath = null;
        try
        {
            var directory = Path.GetDirectoryName(cachePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var cache = new SimilarItemsCache
            {
                References = references,
                ExpiresAt = DateTime.UtcNow.Add(cacheDuration)
            };

            tempPath = cachePath + "." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".tmp";
            var stream = File.Create(tempPath);
            await using (stream.ConfigureAwait(false))
            {
                await JsonSerializer.SerializeAsync(stream, cache, JsonDefaults.Options, cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, cachePath, true);
            tempPath = null;
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Failed to save similar items cache to {CachePath}", cachePath);
        }
        finally
        {
            if (tempPath is not null)
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException ex)
                {
                    _logger.LogDebug(ex, "Failed to delete temporary similar items cache file {TempPath}", tempPath);
                }
            }
        }
    }

    private readonly record struct SimilarSearchContext(BaseItem Item, Type ItemType, BaseItemKind ItemKind, User? User, DtoOptions DtoOptions, int RequestedLimit, IReadOnlyList<Guid> ExcludeArtistIds, HashSet<Guid> ExcludeIds, HashSet<string> ExcludeKeys, List<(BaseItem Item, float Score)> AllResults, CancellationToken CancellationToken);

    private readonly record struct RemoteProviderCall(ISimilarItemsProvider Provider, IRemoteSimilarItemsProvider RemoteProvider, int ProviderOrder, string CachePath);

    private readonly record struct AllowedSimilarItems(IReadOnlyList<BaseItem> Similar, bool Skipped);

    private readonly record struct ProviderMatchContext(Dictionary<string, string[]> AllProviderIds, Dictionary<(string ProviderName, string ProviderId), (float? Score, int Position)> ProviderLookup, Dictionary<string, (BaseItem Item, float Score)> ResolvedByKey, int ProviderOrder);

    private sealed class SimilarItemsCache
    {
        public List<SimilarItemReference>? References { get; set; }

        public DateTime ExpiresAt { get; set; }
    }

    private sealed class StringTupleComparer : IEqualityComparer<(string Key, string Value)>
    {
        public static readonly StringTupleComparer Instance = new();

        public bool Equals((string Key, string Value) x, (string Key, string Value) y)
            => string.Equals(x.Key, y.Key, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(x.Value, y.Value, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Key, string Value) obj)
            => HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Key),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Value));
    }
}
