#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Linq;
using System.Linq.Expressions;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Implementations.Extensions;
using BaseItemEntity = Jellyfin.Database.Implementations.Entities.BaseItemEntity;

namespace Jellyfin.Server.Implementations.Item;

public sealed partial class BaseItemRepository
{
    private static Expression<Func<BaseItemEntity, bool>> BuildLatestPlayedVersionPredicate(JellyfinDbContext context, IQueryable<UserData> inProgress, IQueryable<Guid> inProgressIds)
    {
        Expression<Func<BaseItemEntity, bool>> notInVersionGroup = e => e.IsFolder
            || (e.PrimaryVersionId == null && !context.BaseItems.Any(a => a.PrimaryVersionId == e.Id));

        return notInVersionGroup.Or(BuildNoNewerSiblingPredicate(context, inProgress, inProgressIds));
    }

    private static Expression<Func<BaseItemEntity, bool>> BuildNoNewerSiblingPredicate(JellyfinDbContext context, IQueryable<UserData> inProgress, IQueryable<Guid> inProgressIds)
    {
        return e => !context.BaseItems
                .Where(s => s.Id != e.Id
                    && inProgressIds.Contains(s.Id)
                    && (s.PrimaryVersionId ?? s.Id) == (e.PrimaryVersionId ?? e.Id))
                .Any(s =>
                    inProgress.Where(su => su.ItemId == s.Id).Max(su => su.LastPlayedDate)
                        > inProgress.Where(eu => eu.ItemId == e.Id).Max(eu => eu.LastPlayedDate)
                    || (inProgress.Where(su => su.ItemId == s.Id).Max(su => su.LastPlayedDate)
                            == inProgress.Where(eu => eu.ItemId == e.Id).Max(eu => eu.LastPlayedDate)
                        && s.Id.CompareTo(e.Id) < 0));
    }
}
