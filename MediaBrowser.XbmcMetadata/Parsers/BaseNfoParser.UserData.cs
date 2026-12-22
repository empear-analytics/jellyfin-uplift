using System;
using System.Globalization;
using System.Linq;
using System.Xml;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Extensions;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.XbmcMetadata.Configuration;
using MediaBrowser.XbmcMetadata.Savers;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.XbmcMetadata.Parsers
{
    public partial class BaseNfoParser<T>
        where T : BaseItem
    {
        private void FetchPlayStateDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            UserItemData? userData;

            switch (reader.Name)
            {
                case "playcount":
                    if (!reader.TryReadInt(out var count)
                        || !Guid.TryParse(nfoConfiguration.UserId, out var playCountUserId))
                    {
                        break;
                    }

                    var user = _userManager.GetUserById(playCountUserId);
                    if (user is null)
                    {
                        break;
                    }

                    userData = _userDataManager.GetUserData(user, item);
                    if (userData is null)
                    {
                        break;
                    }

                    userData.PlayCount = count;

                    SaveImportedUserData(user, item, userData);

                    break;
                default:
                    FetchLastPlayedDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchLastPlayedDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            UserItemData? userData;

            switch (reader.Name)
            {
                case "lastplayed":
                    if (!reader.TryReadDateTime(out var lastPlayed)
                        || !Guid.TryParse(nfoConfiguration.UserId, out var lastPlayedUserId))
                    {
                        break;
                    }

                    var lastPlayedUser = _userManager.GetUserById(lastPlayedUserId);
                    if (lastPlayedUser is null)
                    {
                        break;
                    }

                    userData = _userDataManager.GetUserData(lastPlayedUser, item);
                    if (userData is null)
                    {
                        break;
                    }

                    userData.LastPlayedDate = lastPlayed;

                    SaveImportedUserData(lastPlayedUser, item, userData);

                    break;
                default:
                    FetchTitleDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchTitleDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "dateadded":
                    if (reader.TryReadDateTime(out var dateCreated))
                    {
                        item.DateCreated = dateCreated;
                    }

                    break;
                case "originaltitle":
                    item.OriginalTitle = reader.ReadNormalizedString();
                    break;
                case "sortname":
                    item.SortName = reader.ReadNormalizedString();
                    break;
                case "sorttitle":
                    item.ForcedSortName = reader.ReadNormalizedString();
                    break;
                case "language":
                    item.PreferredMetadataLanguage = reader.ReadNormalizedString();
                    break;
                default:
                    FetchNameAndOverviewDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchNameAndOverviewDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "name":
                case "title":
                case "localtitle":
                    item.Name = reader.ReadNormalizedString();
                    break;
                case "criticrating":
                    var criticRatingText = reader.ReadElementContentAsString();
                    if (float.TryParse(criticRatingText, CultureInfo.InvariantCulture, out var value))
                    {
                        item.CriticRating = value;
                    }

                    break;
                default:
                    FetchOverviewDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchOverviewDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "biography":
                case "plot":
                case "review":
                    item.Overview = reader.ReadNormalizedString();
                    break;
                default:
                    FetchCountryCodeAndLockedFieldsDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void ImportWatchedUserData(T item, Guid userId, bool played)
        {
            var user = _userManager.GetUserById(userId);
            if (user is not null)
            {
                UserItemData? userData = _userDataManager.GetUserData(user, item);
                if (userData is not null)
                {
                    userData.Played = played;

                    SaveImportedUserData(user, item, userData);
                }
            }
        }
    }
}
