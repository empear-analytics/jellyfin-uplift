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
    public partial class BaseNfoParser<T>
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

                    SetUniqueProviderId(item, provider, providerId);

                    break;
                default:
                    FetchImageDataFromXmlNode(reader, itemResult, item);
                    break;
            }
        }

        private void SetUniqueProviderId(T item, string? provider, string providerId)
        {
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

        private void SaveImportedUserData(User user, T item, UserItemData userData)
        {
            if (!item.Id.IsEmpty())
            {
                _userDataManager.SaveUserData(user, item, userData, UserDataSaveReason.Import, CancellationToken.None);
            }
        }

        internal XmlReaderSettings GetXmlReaderSettings()
            => new XmlReaderSettings()
            {
                ValidationType = ValidationType.None,
                CheckCharacters = false,
                IgnoreProcessingInstructions = true,
                IgnoreComments = true
            };
    }
}
