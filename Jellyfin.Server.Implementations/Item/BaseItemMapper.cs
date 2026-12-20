#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using Jellyfin.Extensions.Json;
using MediaBrowser.Common;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.LiveTv;
using Microsoft.Extensions.Logging;
using BaseItemDto = MediaBrowser.Controller.Entities.BaseItem;
using BaseItemEntity = Jellyfin.Database.Implementations.Entities.BaseItemEntity;

namespace Jellyfin.Server.Implementations.Item;

/// <summary>
/// Handles mapping between BaseItemEntity (database) and BaseItemDto (domain) objects.
/// </summary>
public static partial class BaseItemMapper
{
    /// <summary>
    /// This holds all the types in the running assemblies
    /// so that we can de-serialize properly when we don't have strong types.
    /// </summary>
    private static readonly ConcurrentDictionary<string, Type?> _typeMap = new ConcurrentDictionary<string, Type?>();

    private static UserData[] DetachUserData(BaseItemEntity entity)
    {
        if (entity.UserData is null || entity.UserData.Count == 0)
        {
            return [];
        }

        var detached = new UserData[entity.UserData.Count];
        var index = 0;
        foreach (var userData in entity.UserData)
        {
            detached[index++] = new UserData
            {
                ItemId = userData.ItemId,
                Item = null,
                UserId = userData.UserId,
                User = null,
                CustomDataKey = userData.CustomDataKey,
                Rating = userData.Rating,
                PlaybackPositionTicks = userData.PlaybackPositionTicks,
                PlayCount = userData.PlayCount,
                IsFavorite = userData.IsFavorite,
                LastPlayedDate = userData.LastPlayedDate,
                Played = userData.Played,
                AudioStreamIndex = userData.AudioStreamIndex,
                SubtitleStreamIndex = userData.SubtitleStreamIndex,
                Likes = userData.Likes,
                RetentionDate = userData.RetentionDate
            };
        }

        return detached;
    }

    private static void ApplyTypeSpecificProperties(BaseItemEntity entity, BaseItemDto dto)
    {
        if (dto is IHasProgramAttributes hasProgramAttributes)
        {
            hasProgramAttributes.IsMovie = entity.IsMovie;
            hasProgramAttributes.IsSeries = entity.IsSeries;
            hasProgramAttributes.EpisodeTitle = entity.EpisodeTitle;
            hasProgramAttributes.IsRepeat = entity.IsRepeat;
        }

        if (dto is LiveTvChannel liveTvChannel)
        {
            liveTvChannel.ServiceName = entity.ExternalServiceId;
        }

        if (dto is Trailer trailer)
        {
            trailer.TrailerTypes = entity.TrailerTypes?.Select(e => (TrailerType)e.Id).ToArray() ?? [];
        }

        if (dto is Video video)
        {
            video.PrimaryVersionId = entity.PrimaryVersionId;

            // The LinkedChildren table is the source of truth for version links
            if (entity.LinkedChildEntities is not null)
            {
                video.LinkedAlternateVersions = entity.LinkedChildEntities
                    // LocalAlternateVersion links belong to Video.LocalAlternateVersions, not here
                    .Where(e => e.ChildType == Database.Implementations.Entities.LinkedChildType.LinkedAlternateVersion)
                    .OrderBy(e => e.SortOrder)
                    .Select(e => new LinkedChild
                    {
                        ItemId = e.ChildId,
                        Type = (MediaBrowser.Controller.Entities.LinkedChildType)e.ChildType
                    })
                    .ToArray();
            }
        }

        ApplySeriesAndArtistProperties(entity, dto);
    }

    private static void ApplySeriesAndArtistProperties(BaseItemEntity entity, BaseItemDto dto)
    {
        if (dto is IHasSeries hasSeriesName)
        {
            hasSeriesName.SeriesName = entity.SeriesName;
            hasSeriesName.SeriesId = entity.SeriesId.GetValueOrDefault();
            hasSeriesName.SeriesPresentationUniqueKey = entity.SeriesPresentationUniqueKey;
        }

        if (dto is Episode episode)
        {
            episode.SeasonName = entity.SeasonName;
            episode.SeasonId = entity.SeasonId.GetValueOrDefault();
        }

        if (dto is IHasArtist hasArtists)
        {
            hasArtists.Artists = entity.Artists?.Split('|', StringSplitOptions.RemoveEmptyEntries) ?? [];
        }

        if (dto is IHasAlbumArtist hasAlbumArtists)
        {
            hasAlbumArtists.AlbumArtists = entity.AlbumArtists?.Split('|', StringSplitOptions.RemoveEmptyEntries) ?? [];
        }

        if (dto is LiveTvProgram program)
        {
            program.ShowId = entity.ShowId;
        }
    }

    private static bool IsDeserializableData([NotNullWhen(true)] string? data, bool skipDeserialization)
    {
        return data is not null && !skipDeserialization;
    }

    /// <summary>
    /// Maps a database image entity to a domain image info.
    /// </summary>
    /// <param name="e">The database image entity.</param>
    /// <param name="appHost">The application host.</param>
    /// <returns>The mapped image info.</returns>
    public static ItemImageInfo MapImageFromEntity(BaseItemImageInfo e, IServerApplicationHost? appHost)
    {
        return new ItemImageInfo()
        {
            Path = appHost?.ExpandVirtualPath(e.Path) ?? e.Path,
            BlurHash = e.Blurhash is null ? null : Encoding.UTF8.GetString(e.Blurhash),
            DateModified = e.DateModified ?? DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc),
            Height = e.Height,
            Width = e.Width,
            Type = (ImageType)e.ImageType
        };
    }

    /// <summary>
    /// Maps a domain image info to a database image entity.
    /// </summary>
    /// <param name="baseItemId">The parent item ID.</param>
    /// <param name="e">The image info to map.</param>
    /// <returns>The mapped database entity.</returns>
    public static BaseItemImageInfo MapImageToEntity(Guid baseItemId, ItemImageInfo e)
    {
        return new BaseItemImageInfo()
        {
            ItemId = baseItemId,
            Id = Guid.NewGuid(),
            Path = e.Path,
            Blurhash = e.BlurHash is null ? null : Encoding.UTF8.GetBytes(e.BlurHash),
            DateModified = e.DateModified,
            Height = e.Height,
            Width = e.Width,
            ImageType = (ImageInfoImageType)e.Type,
            Item = null!
        };
    }

    /// <summary>
    /// Gets the type from a type name string.
    /// </summary>
    /// <param name="typeName">The type name.</param>
    /// <returns>The resolved type, or null.</returns>
    public static Type? GetType(string typeName)
    {
        ArgumentException.ThrowIfNullOrEmpty(typeName);

        return _typeMap.GetOrAdd(typeName, k => AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType(k))
            .FirstOrDefault(t => t is not null));
    }

    /// <summary>
    /// Checks whether a type requires JSON deserialization.
    /// </summary>
    /// <param name="type">The type to check.</param>
    /// <returns>True if the type requires deserialization.</returns>
    public static bool TypeRequiresDeserialization(Type type)
    {
        return type.GetCustomAttribute<RequiresSourceSerialisationAttribute>() == null;
    }

    /// <summary>
    /// Deserializes a BaseItemEntity and sets all properties.
    /// </summary>
    /// <param name="baseItemEntity">The DB entity.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="appHost">The application server Host.</param>
    /// <param name="skipDeserialization">If only mapping should be processed.</param>
    /// <returns>A mapped BaseItem, or null if the item type is unknown.</returns>
    public static BaseItemDto? DeserializeBaseItem(BaseItemEntity baseItemEntity, ILogger logger, IServerApplicationHost? appHost, bool skipDeserialization = false)
    {
        var type = GetType(baseItemEntity.Type);
        if (type is null)
        {
            logger.LogWarning(
                "Skipping item {ItemId} with unknown type '{ItemType}'. This may indicate a removed plugin or database corruption.",
                baseItemEntity.Id,
                baseItemEntity.Type);
            return null;
        }

        BaseItemDto? dto = null;
        if (TypeRequiresDeserialization(type) && IsDeserializableData(baseItemEntity.Data, skipDeserialization))
        {
            try
            {
                dto = JsonSerializer.Deserialize(baseItemEntity.Data, type, JsonDefaults.Options) as BaseItemDto;
            }
            catch (JsonException ex)
            {
                logger.LogError(ex, "Error deserializing item with JSON: {Data}", baseItemEntity.Data);
            }
        }

        if (dto is null)
        {
            dto = Activator.CreateInstance(type) as BaseItemDto ?? throw new InvalidOperationException("Cannot deserialize unknown type.");
        }

        return Map(baseItemEntity, dto, appHost);
    }

    private static string? GetPathToSave(string path, IServerApplicationHost appHost)
    {
        if (path is null)
        {
            return null;
        }

        return appHost.ReverseVirtualPath(path);
    }
}
