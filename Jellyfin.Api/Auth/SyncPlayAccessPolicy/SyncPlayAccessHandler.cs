using System;
using System.Threading.Tasks;
using Jellyfin.Api.Extensions;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.SyncPlay;
using Microsoft.AspNetCore.Authorization;

namespace Jellyfin.Api.Auth.SyncPlayAccessPolicy
{
    /// <summary>
    /// Default authorization handler.
    /// </summary>
    public class SyncPlayAccessHandler : AuthorizationHandler<SyncPlayAccessRequirement>
    {
        private readonly ISyncPlayManager _syncPlayManager;
        private readonly IUserManager _userManager;

        /// <summary>
        /// Initializes a new instance of the <see cref="SyncPlayAccessHandler"/> class.
        /// </summary>
        /// <param name="syncPlayManager">Instance of the <see cref="ISyncPlayManager"/> interface.</param>
        /// <param name="userManager">Instance of the <see cref="IUserManager"/> interface.</param>
        public SyncPlayAccessHandler(
            ISyncPlayManager syncPlayManager,
            IUserManager userManager)
        {
            _syncPlayManager = syncPlayManager;
            _userManager = userManager;
        }

        /// <inheritdoc />
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, SyncPlayAccessRequirement requirement)
        {
            var userId = context.User.GetUserId();
            if (userId.IsEmpty())
            {
                // Unauthenticated requests and API keys carry no user, so there is nothing to
                // check: leave the requirement unsatisfied and let the request be challenged.
                return Task.CompletedTask;
            }

            var user = _userManager.GetUserById(userId);
            if (user is null)
            {
                throw new ResourceNotFoundException();
            }

            if (requirement.RequiredAccess == SyncPlayAccessRequirementType.HasAccess)
            {
                if (HasSyncPlayAccess(user, userId))
                {
                    context.Succeed(requirement);
                }
            }
            else
            {
                HandleGroupRequirement(context, requirement, user, userId);
            }

            return Task.CompletedTask;
        }

        private void HandleGroupRequirement(AuthorizationHandlerContext context, SyncPlayAccessRequirement requirement, User user, Guid userId)
        {
            if (IsGroupRequirementMet(requirement, user, userId))
            {
                context.Succeed(requirement);
            }
        }

        private bool IsGroupRequirementMet(SyncPlayAccessRequirement requirement, User user, Guid userId)
        {
            if (requirement.RequiredAccess == SyncPlayAccessRequirementType.CreateGroup)
            {
                return user.SyncPlayAccess == SyncPlayUserAccessType.CreateAndJoinGroups;
            }

            if (requirement.RequiredAccess == SyncPlayAccessRequirementType.JoinGroup)
            {
                return CanJoinGroups(user);
            }

            if (requirement.RequiredAccess == SyncPlayAccessRequirementType.IsInGroup)
            {
                return _syncPlayManager.IsUserActive(userId);
            }

            return false;
        }

        private static bool CanJoinGroups(User user)
        {
            return user.SyncPlayAccess == SyncPlayUserAccessType.CreateAndJoinGroups
                || user.SyncPlayAccess == SyncPlayUserAccessType.JoinGroups;
        }

        private bool HasSyncPlayAccess(User user, Guid userId)
        {
            return user.SyncPlayAccess is SyncPlayUserAccessType.CreateAndJoinGroups or SyncPlayUserAccessType.JoinGroups
                || _syncPlayManager.IsUserActive(userId);
        }
    }
}
