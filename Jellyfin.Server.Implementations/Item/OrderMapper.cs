#pragma warning disable RS0030 // Do not use banned APIs
#pragma warning disable CA1304 // Specify CultureInfo
#pragma warning disable CA1311 // Specify a culture or use an invariant version
#pragma warning disable CA1862 // Use the 'StringComparison' method overloads to perform case-insensitive string comparisons

using System;
using System.Linq;
using System.Linq.Expressions;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Server.Implementations.Item;

/// <summary>
/// Static class for methods which maps types of ordering to their respecting ordering functions.
/// </summary>
public static partial class OrderMapper
{
    /// <summary>
    /// Creates Func to be executed later with a given BaseItemEntity input for sorting items on query.
    /// </summary>
    /// <param name="sortBy">Item property to sort by.</param>
    /// <param name="query">Context Query.</param>
    /// <param name="jellyfinDbContext">Context.</param>
    /// <returns>Func to be executed later for sorting query.</returns>
    public static Expression<Func<BaseItemEntity, object?>> MapOrderByField(ItemSortBy sortBy, InternalItemsQuery query, JellyfinDbContext jellyfinDbContext)
    {
        if (sortBy == ItemSortBy.DatePlayed)
        {
            // An item's played date is the newest of its own progress and that of its alternate versions,
            // which track progress under their own ids. Matching both in one predicate ORs them together,
            // which no index can serve: the user's whole UserData table gets scanned per sorted row.
            // Two indexed lookups combined by MAX cost a seek each instead.
            var userData = query.User is null
                ? jellyfinDbContext.UserData
                : jellyfinDbContext.UserData.Where(w => w.UserId == query.User.Id);

            return e => userData
                .Where(w => w.ItemId == e.Id)
                .Select(w => w.LastPlayedDate)
                .Concat(userData
                    .Where(w => w.Item!.PrimaryVersionId == e.Id)
                    .Select(w => w.LastPlayedDate))
                .Max();
        }

        return MapOrderByBasicField(sortBy, query, jellyfinDbContext);
    }
}
