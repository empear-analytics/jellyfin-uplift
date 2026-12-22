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

public static partial class OrderMapper
{
    private static Expression<Func<BaseItemEntity, object?>> MapOrderByIndexField(ItemSortBy sortBy, InternalItemsQuery query, JellyfinDbContext jellyfinDbContext)
    {
        return (sortBy, query.User) switch
        {
            (ItemSortBy.Name, _) => e => e.CleanName,
            (ItemSortBy.CommunityRating, _) => e => e.CommunityRating,
            _ => MapOrderByYearField(sortBy, query, jellyfinDbContext)
        };
    }

    private static Expression<Func<BaseItemEntity, object?>> MapOrderByYearField(ItemSortBy sortBy, InternalItemsQuery query, JellyfinDbContext jellyfinDbContext)
    {
        return (sortBy, query.User) switch
        {
            (ItemSortBy.ProductionYear, _) => e => e.ProductionYear,
            (ItemSortBy.CriticRating, _) => e => e.CriticRating,
            _ => MapOrderByBitRateField(sortBy, query, jellyfinDbContext)
        };
    }

    private static Expression<Func<BaseItemEntity, object?>> MapOrderByBitRateField(ItemSortBy sortBy, InternalItemsQuery query, JellyfinDbContext jellyfinDbContext)
    {
        return (sortBy, query.User) switch
        {
            (ItemSortBy.VideoBitRate, _) => e => e.TotalBitrate,
            (ItemSortBy.ParentIndexNumber, _) => e => e.ParentIndexNumber,
            _ => MapOrderByIndexNumberField(sortBy, query, jellyfinDbContext)
        };
    }

    private static Expression<Func<BaseItemEntity, object?>> MapOrderByIndexNumberField(ItemSortBy sortBy, InternalItemsQuery query, JellyfinDbContext jellyfinDbContext)
    {
        return (sortBy, query.User) switch
        {
            (ItemSortBy.IndexNumber, _) => e => e.IndexNumber,
            _ => MapOrderBySeriesField(sortBy, query, jellyfinDbContext)
        };
    }
}
