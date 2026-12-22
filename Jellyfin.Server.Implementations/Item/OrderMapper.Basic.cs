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
    private static Expression<Func<BaseItemEntity, object?>> MapOrderByBasicField(ItemSortBy sortBy, InternalItemsQuery query, JellyfinDbContext jellyfinDbContext)
    {
        return (sortBy, query.User) switch
        {
            (ItemSortBy.AirTime, _) => e => e.SortName,
            (ItemSortBy.Runtime, _) => e => e.RunTimeTicks,
            _ => MapOrderByRandomField(sortBy, query, jellyfinDbContext)
        };
    }

    private static Expression<Func<BaseItemEntity, object?>> MapOrderByRandomField(ItemSortBy sortBy, InternalItemsQuery query, JellyfinDbContext jellyfinDbContext)
    {
        return (sortBy, query.User) switch
        {
            (ItemSortBy.Random, _) => e => EF.Functions.Random(),
            _ => MapOrderByPlayCountField(sortBy, query, jellyfinDbContext)
        };
    }

    private static Expression<Func<BaseItemEntity, object?>> MapOrderByPlayCountField(ItemSortBy sortBy, InternalItemsQuery query, JellyfinDbContext jellyfinDbContext)
    {
        return (sortBy, query.User) switch
        {
            (ItemSortBy.PlayCount, _) => e => e.UserData!.Where(f => f.UserId.Equals(query.User!.Id)).OrderBy(f => f.CustomDataKey).FirstOrDefault()!.PlayCount,
            _ => MapOrderByFavoriteField(sortBy, query, jellyfinDbContext)
        };
    }

    private static Expression<Func<BaseItemEntity, object?>> MapOrderByFavoriteField(ItemSortBy sortBy, InternalItemsQuery query, JellyfinDbContext jellyfinDbContext)
    {
        return (sortBy, query.User) switch
        {
            (ItemSortBy.IsFavoriteOrLiked, _) => e => e.UserData!.Where(f => f.UserId.Equals(query.User!.Id)).OrderBy(f => f.CustomDataKey).Select(f => (bool?)f.IsFavorite).FirstOrDefault() ?? false,
            _ => MapOrderByFolderField(sortBy, query, jellyfinDbContext)
        };
    }

    private static Expression<Func<BaseItemEntity, object?>> MapOrderByFolderField(ItemSortBy sortBy, InternalItemsQuery query, JellyfinDbContext jellyfinDbContext)
    {
        return (sortBy, query.User) switch
        {
            (ItemSortBy.IsFolder, _) => e => e.IsFolder,
            _ => MapOrderByItemField(sortBy, query, jellyfinDbContext)
        };
    }
}
