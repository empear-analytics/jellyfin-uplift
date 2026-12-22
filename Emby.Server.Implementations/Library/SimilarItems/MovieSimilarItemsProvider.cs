#pragma warning disable RS0030 // Do not use banned APIs: Guid == is required inside EF expression trees.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Configuration;
using Microsoft.EntityFrameworkCore;
using BaseItemDto = MediaBrowser.Controller.Entities.BaseItem;

namespace Emby.Server.Implementations.Library.SimilarItems;

/// <summary>
/// Provides similar items for movies and trailers using weighted scoring.
/// </summary>
public sealed class MovieSimilarItemsProvider : ILocalSimilarItemsProvider<Movie>, ILocalSimilarItemsProvider<Trailer>, IBatchLocalSimilarItemsProvider
{
    private const int GenreWeight = 10;
    private const int TagWeight = 5;
    private const int StudioWeight = 5;
    private const int DirectorWeight = 50;
    private const int ActorWeight = 15;

    // Caps the batch fan-out so downstream IN-list sizes (per-source scores, accessible-id
    // load, navigation includes) stay bounded regardless of caller input.
    private const int MaxBatchSourceItems = 64;

    private static readonly (ItemValueType Type, int Weight)[] _itemValueDimensions =
    [
        (ItemValueType.Genre, GenreWeight),
        (ItemValueType.Tags, TagWeight),
        (ItemValueType.Studios, StudioWeight)
    ];

    private static readonly Dictionary<string, int> _personTypeWeights = new(StringComparer.Ordinal)
    {
        [nameof(PersonKind.Director)] = DirectorWeight,
        [nameof(PersonKind.Actor)] = ActorWeight,
        [nameof(PersonKind.GuestStar)] = ActorWeight,
    };

    private static readonly string[] _scoredPersonTypes = [.. _personTypeWeights.Keys];

    private readonly IDbContextFactory<JellyfinDbContext> _dbProvider;
    private readonly IItemQueryHelpers _queryHelpers;
    private readonly IServerConfigurationManager _serverConfigurationManager;
    private readonly ILibraryManager _libraryManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="MovieSimilarItemsProvider"/> class.
    /// </summary>
    /// <param name="dbProvider">The database context factory.</param>
    /// <param name="queryHelpers">The shared query helpers.</param>
    /// <param name="serverConfigurationManager">The server configuration manager.</param>
    /// <param name="libraryManager">The library manager.</param>
    public MovieSimilarItemsProvider(
        IDbContextFactory<JellyfinDbContext> dbProvider,
        IItemQueryHelpers queryHelpers,
        IServerConfigurationManager serverConfigurationManager,
        ILibraryManager libraryManager)
    {
        _dbProvider = dbProvider;
        _queryHelpers = queryHelpers;
        _serverConfigurationManager = serverConfigurationManager;
        _libraryManager = libraryManager;
    }

    /// <inheritdoc/>
    public string Name => "Local Genre/Tag";

    /// <inheritdoc/>
    public MetadataPluginType Type => MetadataPluginType.LocalSimilarityProvider;

    /// <inheritdoc/>
    public async Task<IReadOnlyList<BaseItemDto>> GetSimilarItemsAsync(Movie item, SimilarItemsQuery query, CancellationToken cancellationToken)
    {
        var results = await GetBatchSimilarItemsAsync([item], query, cancellationToken).ConfigureAwait(false);
        return results.TryGetValue(item.Id, out var items) ? items : [];
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<BaseItemDto>> GetSimilarItemsAsync(Trailer item, SimilarItemsQuery query, CancellationToken cancellationToken)
    {
        var results = await GetBatchSimilarItemsAsync([item], query, cancellationToken).ConfigureAwait(false);
        return results.TryGetValue(item.Id, out var items) ? items : [];
    }

    bool ILocalSimilarItemsProvider.Supports(Type itemType)
        => typeof(Movie).IsAssignableFrom(itemType) || typeof(Trailer).IsAssignableFrom(itemType);

    Task<IReadOnlyList<BaseItem>> ILocalSimilarItemsProvider.GetSimilarItemsAsync(BaseItem item, SimilarItemsQuery query, CancellationToken cancellationToken)
        => item switch
        {
            Movie movie => GetSimilarItemsAsync(movie, query, cancellationToken),
            Trailer trailer => GetSimilarItemsAsync(trailer, query, cancellationToken),
            _ => throw new ArgumentException($"Unsupported item type {item.GetType()}", nameof(item))
        };

    /// <inheritdoc/>
    public async Task<Dictionary<Guid, IReadOnlyList<BaseItemDto>>> GetBatchSimilarItemsAsync(
        IReadOnlyList<BaseItemDto> sourceItems,
        SimilarItemsQuery query,
        CancellationToken cancellationToken)
    {
        var includeItemTypes = GetIncludeItemTypes();

        var limit = GetLimit(query);
        var dtoOptions = query.DtoOptions ?? new DtoOptions();

        sourceItems = CapSourceItems(sourceItems);

        var context = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            // Phase 1: Score all candidates per source item
            var sourceIds = sourceItems.Select(i => i.Id).ToList();
            var perSourceScores = await ComputeBatchScoresAsync(sourceIds, context, cancellationToken).ConfigureAwait(false);

            var allCandidateIds = CollectTopCandidateIds(perSourceScores, limit);

            var result = new Dictionary<Guid, IReadOnlyList<BaseItemDto>>();
            if (allCandidateIds.Count == 0)
            {
                return result;
            }

            // Phase 2: One access filter for all candidates
            var filter = CreateAccessFilter(query, includeItemTypes, dtoOptions);

            _queryHelpers.PrepareFilterQuery(filter);
            var baseQuery = _queryHelpers.PrepareItemQuery(context, filter);
            baseQuery = _queryHelpers.TranslateQuery(baseQuery, context, filter);

            var allCandidateIdsList = allCandidateIds.ToList();
            var accessibleItems = await baseQuery
                .WhereOneOrMany(allCandidateIdsList, e => e.Id)
                .Select(e => new { e.Id, e.PresentationUniqueKey, e.PrimaryVersionId })
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            // Phase 3: Pick top IDs per source, dedup by PresentationUniqueKey
            var allOrderedIds = new HashSet<Guid>();
            var perSourceOrderedIds = new Dictionary<Guid, List<Guid>>();

            foreach (var item in sourceItems)
            {
                if (!perSourceScores.TryGetValue(item.Id, out var scores))
                {
                    continue;
                }

                var orderedIds = accessibleItems
                    .Where(x => scores.ContainsKey(x.Id))
                    .OrderByDescending(x => scores.GetValueOrDefault(x.Id))
                    // Two versions of one movie score the same, so name the primary as the
                    // representative of the group rather than whichever came back first.
                    .ThenBy(x => x.PrimaryVersionId.HasValue)
                    .DistinctBy(x => x.PresentationUniqueKey)
                    .Take(limit)
                    .Select(x => x.Id)
                    .ToList();

                if (orderedIds.Count > 0)
                {
                    perSourceOrderedIds[item.Id] = orderedIds;
                    allOrderedIds.UnionWith(orderedIds);
                }
            }

            if (allOrderedIds.Count == 0)
            {
                return result;
            }

            // Phase 4: One entity load for all results
            var entitiesById = await LoadEntitiesByIdAsync(context, allOrderedIds, filter, cancellationToken).ConfigureAwait(false);

            // Phase 5: Split by source, preserving score order
            SplitBySource(perSourceOrderedIds, entitiesById, result);

            return result;
        }
    }

    private List<BaseItemKind> GetIncludeItemTypes()
    {
        var includeItemTypes = new List<BaseItemKind> { BaseItemKind.Movie };
        if (_serverConfigurationManager.Configuration.EnableExternalContentInSuggestions)
        {
            includeItemTypes.Add(BaseItemKind.Trailer);
            includeItemTypes.Add(BaseItemKind.LiveTvProgram);
        }

        return includeItemTypes;
    }

    private static IReadOnlyList<BaseItemDto> CapSourceItems(IReadOnlyList<BaseItemDto> sourceItems)
    {
        if (sourceItems.Count > MaxBatchSourceItems)
        {
            sourceItems = sourceItems.Take(MaxBatchSourceItems).ToList();
        }

        return sourceItems;
    }

    private static int GetLimit(SimilarItemsQuery query)
    {
        return query.Limit ?? 50;
    }

    private InternalItemsQuery CreateAccessFilter(SimilarItemsQuery query, List<BaseItemKind> includeItemTypes, DtoOptions dtoOptions)
    {
        var filter = new InternalItemsQuery(query.User)
        {
            IncludeItemTypes = [.. includeItemTypes],
            ExcludeItemIds = [.. query.ExcludeItemIds],
            DtoOptions = dtoOptions,
            EnableGroupByMetadataKey = true,
            EnableTotalRecordCount = false,
            IsMovie = true,
            IsPlayed = false
        };

        if (query.User is not null)
        {
            _libraryManager.ConfigureUserAccess(filter, query.User);
        }

        return filter;
    }

    private async Task<Dictionary<Guid, BaseItemDto?>> LoadEntitiesByIdAsync(JellyfinDbContext context, HashSet<Guid> allOrderedIds, InternalItemsQuery filter, CancellationToken cancellationToken)
    {
        var allOrderedIdsList = allOrderedIds.ToList();
        var entities = await _queryHelpers.ApplyNavigations(
                context.BaseItems.AsNoTracking().WhereOneOrMany(allOrderedIdsList, e => e.Id),
                filter)
            .AsSplitQuery()
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return entities
            .Select(e => _queryHelpers.DeserializeBaseItem(e, filter.SkipDeserialization))
            .Where(dto => dto is not null)
            .ToDictionary(i => i!.Id);
    }

    private static HashSet<Guid> CollectTopCandidateIds(Dictionary<Guid, Dictionary<Guid, int>> perSourceScores, int limit)
    {
        var allCandidateIds = new HashSet<Guid>();
        foreach (var (_, scores) in perSourceScores)
        {
            allCandidateIds.UnionWith(
                scores.OrderByDescending(kvp => kvp.Value)
                    .Take(limit * 3)
                    .Select(kvp => kvp.Key));
        }

        return allCandidateIds;
    }

    private static void SplitBySource(Dictionary<Guid, List<Guid>> perSourceOrderedIds, Dictionary<Guid, BaseItemDto?> entitiesById, Dictionary<Guid, IReadOnlyList<BaseItemDto>> result)
    {
        foreach (var (sourceId, orderedIds) in perSourceOrderedIds)
        {
            var items = orderedIds
                .Where(entitiesById.ContainsKey)
                .Select(id => entitiesById[id]!)
                .ToList();

            if (items.Count > 0)
            {
                result[sourceId] = items;
            }
        }
    }

    private static async Task<Dictionary<Guid, Dictionary<Guid, int>>> ComputeBatchScoresAsync(List<Guid> sourceIds, JellyfinDbContext context, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, Dictionary<Guid, int>>();
        foreach (var id in sourceIds)
        {
            result[id] = [];
        }

        var hiddenVersionIds = context.BaseItems.AsNoTracking()
            .Where(e => e.PrimaryVersionId != null
                && context.BaseItems.Any(p => p.Id == e.PrimaryVersionId && p.TopParentId == e.TopParentId))
            .Select(e => e.Id);

        var scoreQuery = new ScoreQuery(sourceIds, context, hiddenVersionIds, result);
        foreach (var (valueType, weight) in _itemValueDimensions)
        {
            await ScoreItemValueDimensionAsync(scoreQuery, valueType, weight, cancellationToken).ConfigureAwait(false);
        }

        await ScorePeopleAsync(scoreQuery, cancellationToken).ConfigureAwait(false);

        RemoveSelfMatchesAndEmptyScores(sourceIds, result);

        return result;
    }

    private static async Task ScoreItemValueDimensionAsync(ScoreQuery scoreQuery, ItemValueType valueType, int weight, CancellationToken cancellationToken)
    {
        var sourceIds = scoreQuery.SourceIds;
        var context = scoreQuery.Context;
        var hiddenVersionIds = scoreQuery.HiddenVersionIds;
        var result = scoreQuery.Result;
        var sourceRows = await context.ItemValuesMap.AsNoTracking()
            .Where(m => sourceIds.Contains(m.ItemId) && m.ItemValue.Type == valueType)
            .Select(m => new { m.ItemId, Key = m.ItemValue.CleanValue })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var sourceMap = sourceRows.GroupBy(r => r.ItemId).ToDictionary(g => g.Key, g => g.Select(x => x.Key).ToHashSet());
        var allKeys = sourceMap.Values.SelectMany(v => v).Distinct().ToList();
        if (allKeys.Count == 0)
        {
            return;
        }

        var candidateRows = await context.ItemValuesMap.AsNoTracking()
            .Where(m => !hiddenVersionIds.Contains(m.ItemId) && m.ItemValue.Type == valueType && allKeys.Contains(m.ItemValue.CleanValue))
            .Select(m => new { m.ItemId, Key = m.ItemValue.CleanValue })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var keyToCandidates = candidateRows.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.Select(x => x.ItemId).ToList());
        ApplyDimensionScores(sourceIds, sourceMap, keyToCandidates, new DimensionScoring(weight, result));
    }

    private static async Task ScorePeopleAsync(ScoreQuery scoreQuery, CancellationToken cancellationToken)
    {
        var sourceIds = scoreQuery.SourceIds;
        var context = scoreQuery.Context;
        var hiddenVersionIds = scoreQuery.HiddenVersionIds;
        var result = scoreQuery.Result;

        var personSourceRows = await context.PeopleBaseItemMap.AsNoTracking()
            .Where(m => sourceIds.Contains(m.ItemId) && _scoredPersonTypes.Contains(m.People.PersonType))
            .Select(m => new { m.ItemId, m.PeopleId, m.People.PersonType })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        if (personSourceRows.Count > 0)
        {
            var personCandidateRows = await context.PeopleBaseItemMap.AsNoTracking()
                .Where(m => !hiddenVersionIds.Contains(m.ItemId))
                .Where(m => context.PeopleBaseItemMap
                    .Where(s => sourceIds.Contains(s.ItemId) && _scoredPersonTypes.Contains(s.People.PersonType))
                    .Select(s => s.PeopleId)
                    .Contains(m.PeopleId))
                .Select(m => new { m.ItemId, m.PeopleId })
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            var personToCandidates = personCandidateRows
                .GroupBy(r => r.PeopleId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.ItemId).ToList());

            foreach (var weightGroup in personSourceRows.GroupBy(r => _personTypeWeights[r.PersonType!]))
            {
                var sourceMap = weightGroup
                    .GroupBy(r => r.ItemId)
                    .ToDictionary(g => g.Key, g => g.Select(x => x.PeopleId).ToHashSet());
                ApplyDimensionScores(sourceIds, sourceMap, personToCandidates, new DimensionScoring(weightGroup.Key, result));
            }
        }
    }

    private static void RemoveSelfMatchesAndEmptyScores(List<Guid> sourceIds, Dictionary<Guid, Dictionary<Guid, int>> result)
    {
        foreach (var sourceId in sourceIds)
        {
            var scoreMap = result[sourceId];
            scoreMap.Remove(sourceId);
            if (scoreMap.Count == 0)
            {
                result.Remove(sourceId);
            }
        }
    }

    private static void ApplyDimensionScores<TKey>(
        List<Guid> sourceIds,
        Dictionary<Guid, HashSet<TKey>> sourceMap,
        Dictionary<TKey, List<Guid>> keyToCandidates,
        DimensionScoring scoring)
        where TKey : notnull
    {
        foreach (var sourceId in sourceIds)
        {
            if (!sourceMap.TryGetValue(sourceId, out var sourceKeys))
            {
                continue;
            }

            var scoreMap = scoring.Result[sourceId];
            foreach (var key in sourceKeys)
            {
                AddCandidateScores(keyToCandidates, key, scoring.Weight, scoreMap);
            }
        }
    }

    private static void AddCandidateScores<TKey>(Dictionary<TKey, List<Guid>> keyToCandidates, TKey key, int weight, Dictionary<Guid, int> scoreMap)
        where TKey : notnull
    {
        if (!keyToCandidates.TryGetValue(key, out var candidates))
        {
            return;
        }

        foreach (var candidateId in candidates)
        {
            scoreMap[candidateId] = scoreMap.GetValueOrDefault(candidateId) + weight;
        }
    }

    private readonly record struct ScoreQuery(List<Guid> SourceIds, JellyfinDbContext Context, IQueryable<Guid> HiddenVersionIds, Dictionary<Guid, Dictionary<Guid, int>> Result);

    private readonly record struct DimensionScoring(int Weight, Dictionary<Guid, Dictionary<Guid, int>> Result);
}
