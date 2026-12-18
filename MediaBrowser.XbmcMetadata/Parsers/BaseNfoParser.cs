using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Providers;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Extensions;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.XbmcMetadata.Configuration;
using MediaBrowser.XbmcMetadata.Savers;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.XbmcMetadata.Parsers
{
    /// <summary>
    /// The BaseNfoParser class.
    /// </summary>
    /// <typeparam name="T">The type.</typeparam>
    public class BaseNfoParser<T>
        where T : BaseItem
    {
        private readonly IConfigurationManager _config;
        private readonly IUserManager _userManager;
        private readonly IUserDataManager _userDataManager;
        private readonly IDirectoryService _directoryService;
        private Dictionary<string, string> _validProviderIds;

        /// <summary>
        /// Initializes a new instance of the <see cref="BaseNfoParser{T}" /> class.
        /// </summary>
        /// <param name="logger">Instance of the <see cref="ILogger"/> interface.</param>
        /// <param name="config">Instance of the <see cref="IConfigurationManager"/> interface.</param>
        /// <param name="providerManager">Instance of the <see cref="IProviderManager"/> interface.</param>
        /// <param name="userManager">Instance of the <see cref="IUserManager"/> interface.</param>
        /// <param name="userDataManager">Instance of the <see cref="IUserDataManager"/> interface.</param>
        /// <param name="directoryService">Instance of the <see cref="IDirectoryService"/> interface.</param>
        public BaseNfoParser(
            ILogger logger,
            IConfigurationManager config,
            IProviderManager providerManager,
            IUserManager userManager,
            IUserDataManager userDataManager,
            IDirectoryService directoryService)
        {
            Logger = logger;
            _config = config;
            ProviderManager = providerManager;
            _validProviderIds = new Dictionary<string, string>();
            _userManager = userManager;
            _userDataManager = userDataManager;
            _directoryService = directoryService;
        }

        /// <summary>
        /// Gets the logger.
        /// </summary>
        protected ILogger Logger { get; }

        /// <summary>
        /// Gets the provider manager.
        /// </summary>
        protected IProviderManager ProviderManager { get; }

        /// <summary>
        /// Gets a value indicating whether URLs after a closing XML tag are supported.
        /// </summary>
        protected virtual bool SupportsUrlAfterClosingXmlTag => false;

        /// <summary>
        /// Fetches metadata for an item from one xml file.
        /// </summary>
        /// <param name="item">The <see cref="MetadataResult{T}"/>.</param>
        /// <param name="metadataFile">The metadata file.</param>
        /// <param name="cancellationToken">The <see cref="CancellationToken"/>.</param>
        /// <exception cref="ArgumentNullException"><c>item</c> is <c>null</c>.</exception>
        /// <exception cref="ArgumentException"><c>metadataFile</c> is <c>null</c> or empty.</exception>
        public void Fetch(MetadataResult<T> item, string metadataFile, CancellationToken cancellationToken)
        {
            if (item.Item is null)
            {
                throw new ArgumentException("Item can't be null.", nameof(item));
            }

            ArgumentException.ThrowIfNullOrEmpty(metadataFile);

            _validProviderIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var idInfos = ProviderManager.GetExternalIdInfos(item.Item);

            foreach (var info in idInfos)
            {
                var id = info.Key + "Id";
                _validProviderIds.TryAdd(id, info.Key);
            }

            // Additional Mappings
            _validProviderIds.Add("collectionnumber", "TmdbCollection");
            _validProviderIds.Add("tmdbcolid", "TmdbCollection");
            _validProviderIds.Add("tmdbcol", "TmdbCollection");
            _validProviderIds.Add("imdb_id", "Imdb");

            Fetch(item, metadataFile, GetXmlReaderSettings(), cancellationToken);
        }

        /// <summary>
        /// Fetches the specified item.
        /// </summary>
        /// <param name="item">The <see cref="MetadataResult{T}"/>.</param>
        /// <param name="metadataFile">The metadata file.</param>
        /// <param name="settings">The <see cref="XmlReaderSettings"/>.</param>
        /// <param name="cancellationToken">The <see cref="CancellationToken"/>.</param>
        protected virtual void Fetch(MetadataResult<T> item, string metadataFile, XmlReaderSettings settings, CancellationToken cancellationToken)
        {
            if (!SupportsUrlAfterClosingXmlTag)
            {
                using (var fileStream = File.OpenRead(metadataFile))
                using (var streamReader = new StreamReader(fileStream, Encoding.UTF8))
                using (var reader = XmlReader.Create(streamReader, settings))
                {
                    item.ResetPeople();

                    FetchElementsFromXmlReader(reader, item, cancellationToken);
                }

                return;
            }

            item.ResetPeople();

            // Need to handle a url after the xml data
            // http://kodi.wiki/view/NFO_files/movies

            var xml = File.ReadAllText(metadataFile);

            // Find last closing Tag
            // Need to do this in two steps to account for random > characters after the closing xml
            var index = xml.LastIndexOf("</", StringComparison.Ordinal);

            // If closing tag exists, move to end of Tag
            if (index != -1)
            {
                index = xml.IndexOf('>', index);
            }

            if (index != -1)
            {
                var endingXml = xml.AsSpan().Slice(index);

                ParseProviderLinks(item.Item, endingXml);

                // If the file is just an IMDb url, don't go any further
                if (index == 0)
                {
                    return;
                }

                xml = xml.Substring(0, index + 1);
            }
            else
            {
                // If the file is just provider urls, handle that
                ParseProviderLinks(item.Item, xml);

                return;
            }

            // These are not going to be valid xml so no sense in causing the provider to fail and spamming the log with exceptions
            try
            {
                using (var stringReader = new StringReader(xml))
                using (var reader = XmlReader.Create(stringReader, settings))
                {
                    FetchElementsFromXmlReader(reader, item, cancellationToken);
                }
            }
            catch (XmlException)
            {
            }
        }

        /// <summary>
        /// Parses a XML tag to a provider id.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <param name="xml">The xml tag.</param>
        protected void ParseProviderLinks(T item, ReadOnlySpan<char> xml)
        {
            if (ProviderIdParsers.TryFindImdbId(xml, out var imdbId))
            {
                item.SetProviderId(MetadataProvider.Imdb, imdbId.ToString());
            }

            ParseMovieProviderLinks(item, xml);

            ParseSeriesProviderLinks(item, xml);
        }

        private static void ParseMovieProviderLinks(T item, ReadOnlySpan<char> xml)
        {
            if (item is Movie)
            {
                if (ProviderIdParsers.TryFindTmdbMovieId(xml, out var tmdbId))
                {
                    item.SetProviderId(MetadataProvider.Tmdb, tmdbId.ToString());
                }
            }
        }

        private static void ParseSeriesProviderLinks(T item, ReadOnlySpan<char> xml)
        {
            if (item is Series)
            {
                if (ProviderIdParsers.TryFindTmdbSeriesId(xml, out var tmdbId))
                {
                    item.SetProviderId(MetadataProvider.Tmdb, tmdbId.ToString());
                }

                if (ProviderIdParsers.TryFindTvdbId(xml, out var tvdbId))
                {
                    item.SetProviderId(MetadataProvider.Tvdb, tvdbId.ToString());
                }
            }
        }

        private void FetchElementsFromXmlReader(XmlReader reader, MetadataResult<T> item, CancellationToken cancellationToken)
        {
            reader.MoveToContent();
            reader.Read();

            // Loop through each element
            while (!reader.EOF && reader.ReadState == ReadState.Interactive)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (reader.NodeType == XmlNodeType.Element)
                {
                    FetchDataFromXmlNode(reader, item);
                }
                else
                {
                    reader.Read();
                }
            }
        }

        /// <summary>
        /// Fetches metadata from an XML node.
        /// </summary>
        /// <param name="reader">The <see cref="XmlReader"/>.</param>
        /// <param name="itemResult">The <see cref="MetadataResult{T}"/>.</param>
        protected virtual void FetchDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult)
        {
            var item = itemResult.Item;
            var nfoConfiguration = _config.GetNfoConfiguration();

            switch (reader.Name)
            {
                case "watched":
                    var played = reader.ReadElementContentAsBoolean();
                    if (Guid.TryParse(nfoConfiguration.UserId, out var userId))
                    {
                        ImportWatchedUserData(item, userId, played);
                    }

                    break;
                default:
                    FetchPlayStateDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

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

        private void FetchCountryCodeAndLockedFieldsDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "countrycode":
                    item.PreferredMetadataCountryCode = reader.ReadNormalizedString();
                    break;
                case "lockedfields":
                    {
                        var val = reader.ReadElementContentAsString();

                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            item.LockedFields = val.Split('|').Select(i =>
                            {
                                if (Enum.TryParse(i, true, out MetadataField field))
                                {
                                    return (MetadataField?)field;
                                }

                                return null;
                            }).OfType<MetadataField>().ToArray();
                        }

                        break;
                    }

                default:
                    FetchTaglineCountryAndRatingDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchTaglineCountryAndRatingDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "tagline":
                    item.Tagline = reader.ReadNormalizedString();
                    break;
                case "country":
                    {
                        var val = reader.ReadElementContentAsString();

                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            item.ProductionLocations = val.Split('/')
                                .Select(i => i.Trim())
                                .Where(i => !string.IsNullOrWhiteSpace(i))
                                .ToArray();
                        }

                        break;
                    }

                case "mpaa":
                    item.OfficialRating = reader.ReadNormalizedString();
                    break;
                default:
                    FetchRatingAndRuntimeDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchRatingAndRuntimeDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "customrating":
                    item.CustomRating = reader.ReadNormalizedString();
                    break;
                case "runtime":
                    var runtimeText = reader.ReadElementContentAsString();
                    if (int.TryParse(runtimeText.AsSpan().LeftPart(' '), NumberStyles.Integer, CultureInfo.InvariantCulture, out var runtime))
                    {
                        item.RunTimeTicks = TimeSpan.FromMinutes(runtime).Ticks;
                    }

                    break;
                case "aspectratio":
                    var aspectRatio = reader.ReadNormalizedString();
                    if (!string.IsNullOrEmpty(aspectRatio) && item is IHasAspectRatio hasAspectRatio)
                    {
                        hasAspectRatio.AspectRatio = aspectRatio;
                    }

                    break;
                default:
                    FetchStudioAndPeopleDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchStudioAndPeopleDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "lockdata":
                    item.IsLocked = string.Equals(reader.ReadElementContentAsString(), "true", StringComparison.OrdinalIgnoreCase);
                    break;
                case "studio":
                    var studio = reader.ReadNormalizedString();
                    if (!string.IsNullOrEmpty(studio))
                    {
                        item.AddStudio(studio);
                    }

                    break;
                case "director":
                    foreach (var director in reader.GetPersonArray(PersonKind.Director))
                    {
                        itemResult.AddPerson(director);
                    }

                    break;
                case "credits":
                    {
                        ReadCreditsFromXmlNode(reader, itemResult);
                        break;
                    }

                default:
                    FetchWriterAndActorDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private static void ReadCreditsFromXmlNode(XmlReader reader, MetadataResult<T> itemResult)
        {
            var val = reader.ReadElementContentAsString();

            if (!string.IsNullOrWhiteSpace(val))
            {
                var parts = val.Split('/').Select(i => i.Trim())
                    .Where(i => !string.IsNullOrEmpty(i));

                foreach (var p in parts.Select(v => new PersonInfo { Name = v.Trim(), Type = PersonKind.Writer }))
                {
                    if (string.IsNullOrWhiteSpace(p.Name))
                    {
                        continue;
                    }

                    itemResult.AddPerson(p);
                }
            }
        }

        private void FetchWriterAndActorDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "writer":
                    foreach (var writer in reader.GetPersonArray(PersonKind.Writer))
                    {
                        itemResult.AddPerson(writer);
                    }

                    break;
                case "actor":
                    var person = reader.GetPersonFromXmlNode();
                    if (person is not null)
                    {
                        itemResult.AddPerson(person);
                    }

                    break;
                default:
                    FetchTrailerDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchTrailerDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "trailer":
                    var trailer = reader.ReadNormalizedString();
                    if (!string.IsNullOrEmpty(trailer))
                    {
                        if (trailer.StartsWith("plugin://plugin.video.youtube/?action=play_video&videoid=", StringComparison.OrdinalIgnoreCase))
                        {
                            // Deprecated format
                            item.AddTrailerUrl(trailer.Replace(
                                "plugin://plugin.video.youtube/?action=play_video&videoid=",
                                BaseNfoSaver.YouTubeWatchUrl,
                                StringComparison.OrdinalIgnoreCase));

                            var suggestedUrl = trailer.Replace(
                                "plugin://plugin.video.youtube/?action=play_video&videoid=",
                                "plugin://plugin.video.youtube/play/?video_id=",
                                StringComparison.OrdinalIgnoreCase);
                            Logger.LogWarning("Trailer URL uses a deprecated format : {Url}. Using {NewUrl} instead is advised.", trailer, suggestedUrl);
                        }
                        else if (trailer.StartsWith("plugin://plugin.video.youtube/play/?video_id=", StringComparison.OrdinalIgnoreCase))
                        {
                            // Proper format
                            item.AddTrailerUrl(trailer.Replace(
                                "plugin://plugin.video.youtube/play/?video_id=",
                                BaseNfoSaver.YouTubeWatchUrl,
                                StringComparison.OrdinalIgnoreCase));
                        }
                    }

                    break;
                default:
                    FetchDisplayOrderDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchDisplayOrderDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "displayorder":
                    var displayOrder = reader.ReadNormalizedString();
                    if (!string.IsNullOrEmpty(displayOrder) && item is IHasDisplayOrder hasDisplayOrder)
                    {
                        hasDisplayOrder.DisplayOrder = displayOrder;
                    }

                    break;
                default:
                    FetchYearAndRatingDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchYearAndRatingDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "year":
                    if (reader.TryReadInt(out var productionYear) && productionYear > 1850)
                    {
                        item.ProductionYear = productionYear;
                    }

                    break;
                case "rating":
                    var rating = reader.ReadElementContentAsString().Replace(',', '.');
                    // All external meta is saving this as '.' for decimal I believe...but just to be sure
                    if (float.TryParse(rating, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var communityRating))
                    {
                        item.CommunityRating = communityRating;
                    }

                    break;
                case "ratings":
                    FetchFromRatingsNode(reader, item);
                    break;
                // For NFO files that have a separate community rating tag instead of using the ratings node with a name, or standard rating tag
                default:
                    FetchCommunityRatingDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchCommunityRatingDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "communityrating":
                    var communityRatingText = reader.ReadElementContentAsString().Replace(',', '.');
                    if (IsCommunityRatingInRange(communityRatingText, out var communityRatingValue))
                    {
                        item.CommunityRating = communityRatingValue;
                    }

                    break;
                default:
                    FetchReleaseDateDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchReleaseDateDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "aired":
                case "formed":
                case "premiered":
                case "releasedate":
                    if (reader.TryReadDateTimeExact(nfoConfiguration.ReleaseDateFormat, out var releaseDate))
                    {
                        item.PremiereDate = releaseDate;

                        // Production year can already be set by the year tag
                        item.ProductionYear ??= releaseDate.Year;
                    }

                    break;
                default:
                    FetchEndDateDataFromXmlNode(reader, itemResult, item, nfoConfiguration);
                    break;
            }
        }

        private void FetchEndDateDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item, XbmcMetadataOptions nfoConfiguration)
        {
            switch (reader.Name)
            {
                case "enddate":
                    if (reader.TryReadDateTimeExact(nfoConfiguration.ReleaseDateFormat, out var endDate))
                    {
                        item.EndDate = endDate;
                    }

                    break;
                default:
                    FetchGenreDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }

        private void FetchGenreDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "genre":
                    {
                        var val = reader.ReadElementContentAsString();

                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            var parts = val.Split('/')
                                .Select(i => i.Trim())
                                .Where(i => !string.IsNullOrWhiteSpace(i));

                            foreach (var p in parts)
                            {
                                item.AddGenre(p);
                            }
                        }

                        break;
                    }

                default:
                    FetchTagAndFileInfoDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }

        private void FetchTagAndFileInfoDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "style":
                case "tag":
                    var tag = reader.ReadNormalizedString();
                    if (!string.IsNullOrEmpty(tag))
                    {
                        item.AddTag(tag);
                    }

                    break;
                case "fileinfo":
                    FetchFromFileInfoNode(reader, item);
                    break;
                default:
                    FetchUniqueIdDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }

        private void FetchUniqueIdDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "uniqueid":
                    if (reader.IsEmptyElement)
                    {
                        reader.Read();
                        break;
                    }

                    var provider = reader.GetAttribute("type");
                    var providerId = reader.ReadElementContentAsString();

                    if (!string.IsNullOrEmpty(provider))
                    {
                        if (_validProviderIds.TryGetValue(provider, out string? normalizedProvider))
                        {
                            item.TrySetProviderId(normalizedProvider, providerId);
                        }
                        else
                        {
                            item.TrySetProviderId(provider, providerId);
                        }
                    }

                    break;
                default:
                    FetchImageDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }

        private void FetchImageDataFromXmlNode(XmlReader reader, MetadataResult<T> itemResult, T item)
        {
            switch (reader.Name)
            {
                case "thumb":
                    FetchThumbNode(reader, itemResult, "thumb");
                    break;
                case "fanart":
                    {
                        if (reader.IsEmptyElement)
                        {
                            reader.Read();
                            break;
                        }

                        using var subtree = reader.ReadSubtree();
                        if (!subtree.ReadToDescendant("thumb"))
                        {
                            break;
                        }

                        FetchThumbNode(subtree, itemResult, "fanart");
                        break;
                    }

                default:
                    string readerName = reader.Name;
                    if (_validProviderIds.TryGetValue(readerName, out string? providerIdValue))
                    {
                        var id = reader.ReadElementContentAsString();
                        item.TrySetProviderId(providerIdValue, id);
                    }
                    else
                    {
                        reader.Skip();
                    }

                    break;
            }
        }

        private static bool IsCommunityRatingInRange(string communityRatingText, out float communityRatingValue)
        {
            return float.TryParse(communityRatingText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out communityRatingValue)
            && communityRatingValue >= 0 && communityRatingValue <= 10;
        }

        private void SaveImportedUserData(User user, T item, UserItemData userData)
        {
            if (!item.Id.IsEmpty())
            {
                _userDataManager.SaveUserData(user, item, userData, UserDataSaveReason.Import, CancellationToken.None);
            }
        }

        private void FetchThumbNode(XmlReader reader, MetadataResult<T> itemResult, string parentNode)
        {
            var artType = reader.GetAttribute("aspect");
            var val = reader.ReadElementContentAsString();

            // artType is null if the thumb node is a child of the fanart tag
            // -> set image type to fanart
            if (string.IsNullOrWhiteSpace(artType) && parentNode.Equals("fanart", StringComparison.Ordinal))
            {
                artType = "fanart";
            }
            else if (string.IsNullOrWhiteSpace(artType))
            {
                // Sonarr writes thumb tags for posters without aspect property
                artType = "poster";
            }

            // skip:
            // - empty uri
            // - tag containing '.' because we can't set images for seasons, episodes or movie sets within series or movies
            if (string.IsNullOrEmpty(val) || artType.Contains('.', StringComparison.Ordinal))
            {
                return;
            }

            ImageType imageType = GetImageType(artType);

            if (!Uri.TryCreate(val, UriKind.Absolute, out var uri))
            {
                Logger.LogError("Image location {Path} specified in nfo file for {ItemName} is not a valid URL or file path.", val, itemResult.Item.Name);
                return;
            }

            AddImageFromNfo(itemResult, val, uri, imageType);
        }

        private void AddImageFromNfo(MetadataResult<T> itemResult, string val, Uri uri, ImageType imageType)
        {
            if (uri.IsFile)
            {
                // only allow one item of each type
                if (itemResult.Images.Any(x => x.Type == imageType))
                {
                    return;
                }

                var fileSystemMetadata = _directoryService.GetFile(val);
                // nonexistent file returns null
                if (fileSystemMetadata is null || !fileSystemMetadata.Exists)
                {
                    Logger.LogWarning("Artwork file {Path} specified in nfo file for {ItemName} does not exist.", uri, itemResult.Item.Name);
                    return;
                }

                itemResult.Images.Add(new LocalImageInfo()
                {
                    FileInfo = fileSystemMetadata,
                    Type = imageType
                });
            }
            else
            {
                // only allow one item of each type
                if (itemResult.RemoteImages.Any(x => x.Type == imageType))
                {
                    return;
                }

                itemResult.RemoteImages.Add((uri.ToString(), imageType));
            }
        }

        private void FetchFromFileInfoNode(XmlReader parentReader, T item)
        {
            if (parentReader.IsEmptyElement)
            {
                parentReader.Read();
                return;
            }

            using var reader = parentReader.ReadSubtree();
            reader.MoveToContent();
            reader.Read();

            // Loop through each element
            while (!reader.EOF && reader.ReadState == ReadState.Interactive)
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    reader.Read();
                    continue;
                }

                switch (reader.Name)
                {
                    case "streamdetails":
                        FetchFromStreamDetailsNode(reader, item);
                        break;
                    default:
                        reader.Skip();
                        break;
                }
            }
        }

        private void FetchFromStreamDetailsNode(XmlReader parentReader, T item)
        {
            if (parentReader.IsEmptyElement)
            {
                parentReader.Read();
                return;
            }

            using var reader = parentReader.ReadSubtree();
            reader.MoveToContent();
            reader.Read();

            // Loop through each element
            while (!reader.EOF && reader.ReadState == ReadState.Interactive)
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    reader.Read();
                    continue;
                }

                switch (reader.Name)
                {
                    case "video":
                        FetchFromVideoNode(reader, item);
                        break;
                    case "subtitle":
                        FetchFromSubtitleNode(reader, item);
                        break;
                    default:
                        reader.Skip();
                        break;
                }
            }
        }

        private void FetchFromVideoNode(XmlReader parentReader, T item)
        {
            if (parentReader.IsEmptyElement)
            {
                parentReader.Read();
                return;
            }

            using var reader = parentReader.ReadSubtree();
            reader.MoveToContent();
            reader.Read();

            // Loop through each element
            while (!reader.EOF && reader.ReadState == ReadState.Interactive)
            {
                if (reader.NodeType != XmlNodeType.Element || item is not Video video)
                {
                    reader.Read();
                    continue;
                }

                switch (reader.Name)
                {
                    case "format3d":
                        ReadVideo3DFormat(reader, video);

                        break;
                    case "aspect":
                        video.AspectRatio = reader.ReadNormalizedString();
                        break;
                    case "width":
                        video.Width = reader.ReadElementContentAsInt();
                        break;
                    case "height":
                        video.Height = reader.ReadElementContentAsInt();
                        break;
                    case "durationinseconds":
                        video.RunTimeTicks = new TimeSpan(0, 0, reader.ReadElementContentAsInt()).Ticks;
                        break;
                    default:
                        reader.Skip();
                        break;
                }
            }
        }

        private static void ReadVideo3DFormat(XmlReader reader, Video video)
        {
            var format = reader.ReadElementContentAsString();
            if (string.Equals("HSBS", format, StringComparison.OrdinalIgnoreCase))
            {
                video.Video3DFormat = Video3DFormat.HalfSideBySide;
            }
            else if (string.Equals("HTAB", format, StringComparison.OrdinalIgnoreCase))
            {
                video.Video3DFormat = Video3DFormat.HalfTopAndBottom;
            }
            else if (string.Equals("FTAB", format, StringComparison.OrdinalIgnoreCase))
            {
                video.Video3DFormat = Video3DFormat.FullTopAndBottom;
            }
            else if (string.Equals("FSBS", format, StringComparison.OrdinalIgnoreCase))
            {
                video.Video3DFormat = Video3DFormat.FullSideBySide;
            }
            else if (string.Equals("MVC", format, StringComparison.OrdinalIgnoreCase))
            {
                video.Video3DFormat = Video3DFormat.MVC;
            }
        }

        private void FetchFromSubtitleNode(XmlReader parentReader, T item)
        {
            if (parentReader.IsEmptyElement)
            {
                parentReader.Read();
                return;
            }

            using var reader = parentReader.ReadSubtree();
            reader.MoveToContent();
            reader.Read();

            // Loop through each element
            while (!reader.EOF && reader.ReadState == ReadState.Interactive)
            {
                if (ReadSubtitleElement(reader, item))
                {
                    continue;
                }
            }
        }

        private static bool ReadSubtitleElement(XmlReader reader, T item)
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                reader.Read();
                return true;
            }

            switch (reader.Name)
            {
                case "language":
                    _ = reader.ReadElementContentAsString();
                    if (item is Video video)
                    {
                        video.HasSubtitles = true;
                    }

                    break;
                default:
                    reader.Skip();
                    break;
            }

            return false;
        }

        private void FetchFromRatingsNode(XmlReader parentReader, T item)
        {
            if (parentReader.IsEmptyElement)
            {
                parentReader.Read();
                return;
            }

            using var reader = parentReader.ReadSubtree();
            reader.MoveToContent();
            reader.Read();

            // Loop through each element
            while (!reader.EOF && reader.ReadState == ReadState.Interactive)
            {
                if (ReadRatingElement(reader, item))
                {
                    continue;
                }
            }
        }

        private bool ReadRatingElement(XmlReader reader, T item)
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                switch (reader.Name)
                {
                    case "rating":
                        {
                            if (reader.IsEmptyElement)
                            {
                                reader.Read();
                                return true;
                            }

                            var ratingName = reader.GetAttribute("name");

                            using var subtree = reader.ReadSubtree();
                            FetchFromRatingNode(subtree, item, ratingName);

                            break;
                        }

                    default:
                        reader.Skip();
                        break;
                }
            }
            else
            {
                reader.Read();
            }

            return false;
        }

        private void FetchFromRatingNode(XmlReader reader, T item, string? ratingName)
        {
            reader.MoveToContent();
            reader.Read();

            // Loop through each element
            while (!reader.EOF && reader.ReadState == ReadState.Interactive)
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    switch (reader.Name)
                    {
                        case "value":
                            ApplyRatingValueFromXmlNode(reader, item, ratingName);

                            break;
                        default:
                            reader.Skip();
                            break;
                    }
                }
                else
                {
                    reader.Read();
                }
            }
        }

        private static void ApplyRatingValueFromXmlNode(XmlReader reader, T item, string? ratingName)
        {
            var val = reader.ReadElementContentAsString();

            if (float.TryParse(val, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var ratingValue))
            {
                // if ratingName contains tomato --> assume critic rating
                if (IsTomatoCriticRatingName(ratingName))
                {
                    if (!ratingName.Contains("avg", StringComparison.OrdinalIgnoreCase))
                    {
                        item.CriticRating = ratingValue;
                    }
                }
                else
                {
                    item.CommunityRating = ratingValue;
                }
            }
        }

        private static bool IsTomatoCriticRatingName([NotNullWhen(true)] string? ratingName)
        {
            return ratingName is not null
                && ratingName.Contains("tomato", StringComparison.OrdinalIgnoreCase)
                && !ratingName.Contains("audience", StringComparison.OrdinalIgnoreCase);
        }

        internal XmlReaderSettings GetXmlReaderSettings()
            => new XmlReaderSettings()
            {
                ValidationType = ValidationType.None,
                CheckCharacters = false,
                IgnoreProcessingInstructions = true,
                IgnoreComments = true
            };

        /// <summary>
        /// Parses the <see cref="ImageType"/> from the NFO aspect property.
        /// </summary>
        /// <param name="aspect">The NFO aspect property.</param>
        /// <returns>The <see cref="ImageType"/>.</returns>
        private static ImageType GetImageType(string aspect)
        {
            return aspect switch
            {
                "banner" => ImageType.Banner,
                "clearlogo" => ImageType.Logo,
                "discart" => ImageType.Disc,
                _ => GetArtworkImageType(aspect),
            };
        }

        private static ImageType GetArtworkImageType(string aspect)
        {
            return aspect switch
            {
                "landscape" => ImageType.Thumb,
                "clearart" => ImageType.Art,
                "fanart" => ImageType.Backdrop,
                // unknown type (including "poster") --> primary
                _ => ImageType.Primary,
            };
        }
    }
}
