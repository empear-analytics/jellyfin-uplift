#nullable disable

#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MetadataProvider = MediaBrowser.Model.Entities.MetadataProvider;

namespace MediaBrowser.Controller.Entities
{
    public partial class UserViewBuilder
    {
        private static bool Filter(
            BaseItem item,
            User user,
            InternalItemsQuery query,
            FilterServices services)
        {
            if (IsOutsideNameOrTypeFilters(item, query))
            {
                return false;
            }

            if (query.IsVirtualItem.HasValue && item.IsVirtualItem != query.IsVirtualItem.Value)
            {
                return false;
            }

            if (query.IsFolder.HasValue && query.IsFolder.Value != item.IsFolder)
            {
                return false;
            }

            if (IsUserDataMismatch(item, user, query, services.UserDataManager))
            {
                return false;
            }

            // IsPlayed is answered by the collection Filter() overload for folders and leaves alike.

            if (IsLockedOrProviderIdMismatch(item, query))
            {
                return false;
            }

            if (IsParentalRatingMismatch(item, query))
            {
                return false;
            }

            if (IsOutsideGenreStudioImageOrYear(item, query, services.LibraryManager))
            {
                return false;
            }

            if (IsOutsideRatingIdOrTagFilters(item, query))
            {
                return false;
            }

            if (query.MinCriticRating.HasValue)
            {
                var val = query.MinCriticRating.Value;

                if (!(item.CriticRating.HasValue && item.CriticRating >= val))
                {
                    return false;
                }
            }

            if (query.MinIndexNumber.HasValue)
            {
                var val = query.MinIndexNumber.Value;

                if (!(item.IndexNumber.HasValue && item.IndexNumber.Value >= val))
                {
                    return false;
                }
            }

            if (query.MinPremiereDate.HasValue)
            {
                var val = query.MinPremiereDate.Value;

                if (!(item.PremiereDate.HasValue && item.PremiereDate.Value >= val))
                {
                    return false;
                }
            }

            if (query.MaxPremiereDate.HasValue)
            {
                var val = query.MaxPremiereDate.Value;

                if (!(item.PremiereDate.HasValue && item.PremiereDate.Value <= val))
                {
                    return false;
                }
            }

            if (IsParentIndexNumberMismatch(item, query))
            {
                return false;
            }

            if (query.ExcludeItemIds.Contains(item.Id))
            {
                return false;
            }

            return true;
        }

        private static bool IsUserDataMismatch(BaseItem item, User user, InternalItemsQuery query, IUserDataManager userDataManager)
        {
            UserItemData userData = null;

            if (query.IsLiked.HasValue)
            {
                userData = userDataManager.GetUserData(user, item);
                if (!userData.Likes.HasValue || userData.Likes != query.IsLiked.Value)
                {
                    return true;
                }
            }

            return IsFavoriteOrLikedMismatch(new UserDataContext(item, user, query, userDataManager), userData);
        }

        private static bool IsFavoriteOrLikedMismatch(UserDataContext context, UserItemData userData)
        {
            if (context.Query.IsFavoriteOrLiked.HasValue)
            {
                userData ??= context.UserDataManager.GetUserData(context.User, context.Item);
                var isFavoriteOrLiked = userData.IsFavorite || (userData.Likes ?? false);

                if (isFavoriteOrLiked != context.Query.IsFavoriteOrLiked.Value)
                {
                    return true;
                }
            }

            return IsFavoriteOrResumableMismatch(context, userData);
        }

        private static bool IsFavoriteOrResumableMismatch(UserDataContext context, UserItemData userData)
        {
            if (context.Query.IsFavorite.HasValue)
            {
                userData ??= context.UserDataManager.GetUserData(context.User, context.Item);
                if (userData.IsFavorite != context.Query.IsFavorite.Value)
                {
                    return true;
                }
            }

            return IsResumableMismatch(context, userData);
        }

        private static bool IsResumableMismatch(UserDataContext context, UserItemData userData)
        {
            if (context.Query.IsResumable.HasValue)
            {
                userData ??= context.UserDataManager.GetUserData(context.User, context.Item);
                var isResumable = userData.PlaybackPositionTicks > 0;

                if (isResumable != context.Query.IsResumable.Value)
                {
                    return true;
                }
            }

            return false;
        }

        private readonly record struct FilterServices(IUserDataManager UserDataManager, ILibraryManager LibraryManager);

        private readonly record struct UserDataContext(BaseItem Item, User User, InternalItemsQuery Query, IUserDataManager UserDataManager);
    }
}
