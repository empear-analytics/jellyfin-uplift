#pragma warning disable RS0030 // Do not use banned APIs
#pragma warning disable CA1304 // Specify CultureInfo
#pragma warning disable CA1309 // Use ordinal string comparison
#pragma warning disable CA1311 // Specify a culture or use an invariant version
#pragma warning disable CA1307 // Specify StringComparison for clarity
#pragma warning disable CA1862 // Use the 'StringComparison' method overloads to perform case-insensitive string comparisons

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.MatchCriteria;
using Jellyfin.Extensions;
using Jellyfin.Server.Implementations.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using Microsoft.EntityFrameworkCore;
using BaseItemEntity = Jellyfin.Database.Implementations.Entities.BaseItemEntity;

namespace Jellyfin.Server.Implementations.Item;

public sealed partial class BaseItemRepository
{
    private IQueryable<BaseItemEntity> ApplyItemTypeFilters(IQueryable<BaseItemEntity> baseQuery, InternalItemsQuery filter, BaseItemKind[] includeTypes)
    {
        if (filter.IncludeItemTypes.Length == 0)
        {
            var excludeTypes = filter.ExcludeItemTypes;
            baseQuery = ApplyExcludedItemTypeFilters(baseQuery, excludeTypes);
        }
        else
        {
            string[] types = includeTypes.Select(f => _itemTypeLookup.BaseItemKindNames.GetValueOrDefault(f)).Where(e => e != null).ToArray()!;
            baseQuery = baseQuery.WhereOneOrMany(types, f => f.Type);
        }

        return baseQuery;
    }

    private IQueryable<BaseItemEntity> ApplyExcludedItemTypeFilters(IQueryable<BaseItemEntity> baseQuery, BaseItemKind[] excludeTypes)
    {
        if (excludeTypes.Length == 1)
        {
            if (_itemTypeLookup.BaseItemKindNames.TryGetValue(excludeTypes[0], out var excludeTypeName))
            {
                baseQuery = baseQuery.Where(e => e.Type != excludeTypeName);
            }
        }
        else if (excludeTypes.Length > 1)
        {
            var excludeTypeName = CollectExcludedTypeNames(excludeTypes);
            baseQuery = baseQuery.Where(e => !excludeTypeName.Contains(e.Type));
        }

        return baseQuery;
    }

    private List<string> CollectExcludedTypeNames(BaseItemKind[] excludeTypes)
    {
        var excludeTypeName = new List<string>();
        foreach (var excludeType in excludeTypes)
        {
            if (_itemTypeLookup.BaseItemKindNames.TryGetValue(excludeType, out var baseItemKindName))
            {
                excludeTypeName.Add(baseItemKindName!);
            }
        }

        return excludeTypeName;
    }
}
