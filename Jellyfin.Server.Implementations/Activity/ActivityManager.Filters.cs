using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Data.Events;
using Jellyfin.Data.Queries;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Model.Activity;
using MediaBrowser.Model.Querying;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Server.Implementations.Activity;

public partial class ActivityManager
{
    private static IQueryable<ExpandedActivityLog> ApplyUserAndDateFilters(IQueryable<ExpandedActivityLog> entries, ActivityLogQuery query)
    {
        if (query.HasUserId is not null)
        {
            entries = entries.Where(e => e.ActivityLog.UserId.Equals(default) != query.HasUserId.Value);
        }

        if (query.MinDate is not null)
        {
            entries = entries.Where(e => e.ActivityLog.DateCreated >= query.MinDate.Value);
        }

        if (query.MaxDate is not null)
        {
            entries = entries.Where(e => e.ActivityLog.DateCreated <= query.MaxDate.Value);
        }

        return entries;
    }

    private static IQueryable<ExpandedActivityLog> ApplyTextFilters(IQueryable<ExpandedActivityLog> entries, ActivityLogQuery query)
    {
        if (!string.IsNullOrEmpty(query.Name))
        {
            entries = entries.Where(e => EF.Functions.Like(e.ActivityLog.Name, $"%{query.Name}%"));
        }

        if (!string.IsNullOrEmpty(query.Overview))
        {
            entries = entries.Where(e => EF.Functions.Like(e.ActivityLog.Overview, $"%{query.Overview}%"));
        }

        if (!string.IsNullOrEmpty(query.ShortOverview))
        {
            entries = entries.Where(e => EF.Functions.Like(e.ActivityLog.ShortOverview, $"%{query.ShortOverview}%"));
        }

        if (!string.IsNullOrEmpty(query.Type))
        {
            entries = entries.Where(e => EF.Functions.Like(e.ActivityLog.Type, $"%{query.Type}%"));
        }

        return entries;
    }
}
