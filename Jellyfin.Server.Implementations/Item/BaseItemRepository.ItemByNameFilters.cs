#pragma warning disable RS0030 // Do not use banned APIs
#pragma warning disable CA1304 // Specify CultureInfo
#pragma warning disable CA1311 // Specify a culture or use an invariant version
#pragma warning disable CA1862 // Use the 'StringComparison' method overloads to perform case-insensitive string comparisons

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using Jellyfin.Server.Implementations.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.EntityFrameworkCore;
using BaseItemEntity = Jellyfin.Database.Implementations.Entities.BaseItemEntity;

namespace Jellyfin.Server.Implementations.Item;

public sealed partial class BaseItemRepository
{
    private IQueryable<BaseItemEntity> ApplyItemValueByNameFilters(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, IReadOnlyList<string> itemByNameTypes, IQueryable<BaseItemEntity> accessibleItems)
    {
        foreach (var (kind, valueTypes) in _itemByNameValueTypes)
        {
            var typeName = _itemTypeLookup.BaseItemKindNames[kind];
            if (!itemByNameTypes.Contains(typeName))
            {
                continue;
            }

            baseQuery = baseQuery.Where(e => e.Type != typeName
                || context.ItemValues.Any(v => valueTypes.Contains(v.Type) && v.CleanValue == e.CleanName
                    && context.ItemValuesMap.Any(m => m.ItemValueId == v.ItemValueId && accessibleItems.Any(i => i.Id == m.ItemId))));
        }

        return baseQuery;
    }

    private IQueryable<BaseItemEntity> ApplyPersonByNameFilter(IQueryable<BaseItemEntity> baseQuery, JellyfinDbContext context, IReadOnlyList<string> itemByNameTypes, IQueryable<BaseItemEntity> accessibleItems)
    {
        var personType = _itemTypeLookup.BaseItemKindNames[BaseItemKind.Person];
        if (itemByNameTypes.Contains(personType))
        {
            baseQuery = baseQuery.Where(e => e.Type != personType
                || context.Peoples.Any(p => p.Name == e.Name
                    && context.PeopleBaseItemMap.Any(m => m.PeopleId == p.Id && accessibleItems.Any(i => i.Id == m.ItemId))));
        }

        return baseQuery;
    }
}
