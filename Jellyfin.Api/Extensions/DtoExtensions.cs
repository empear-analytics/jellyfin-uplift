using System.Collections.Generic;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Api.Extensions;

/// <summary>
/// Dto Extensions.
/// </summary>
public static class DtoExtensions
{
    /// <summary>
    /// Gets the BaseItemKind values associated with the specified CollectionType.
    /// </summary>
    /// <param name="collectionType">The collection type to map to BaseItemKind values.</param>
    /// <returns>An array of BaseItemKind values that correspond to the collection type.</returns>
    public static BaseItemKind[] GetBaseItemKindsForCollectionType(CollectionType? collectionType)
    {
        switch (collectionType)
        {
            case CollectionType.movies:
                return [BaseItemKind.Movie];
            case CollectionType.tvshows:
                return [BaseItemKind.Series];
            case CollectionType.music:
                return [BaseItemKind.MusicAlbum];
            case CollectionType.musicvideos:
                return [BaseItemKind.MusicVideo];
            default:
                return GetBaseItemKindsForOtherCollectionType(collectionType);
        }
    }

    private static BaseItemKind[] GetBaseItemKindsForOtherCollectionType(CollectionType? collectionType)
    {
        switch (collectionType)
        {
            case CollectionType.books:
                return [BaseItemKind.Book, BaseItemKind.AudioBook];
            case CollectionType.boxsets:
                return [BaseItemKind.BoxSet];
            case CollectionType.homevideos:
            case CollectionType.photos:
                return [BaseItemKind.Video, BaseItemKind.Photo];
            case CollectionType.folders:
                return [];
            default:
                return [BaseItemKind.Video, BaseItemKind.Audio, BaseItemKind.Photo, BaseItemKind.Movie, BaseItemKind.Series];
        }
    }

    /// <summary>
    /// Add additional DtoOptions.
    /// </summary>
    /// <remarks>
    /// Converted from IHasDtoOptions.
    /// Legacy order: 3.
    /// </remarks>
    /// <param name="dtoOptions">DtoOptions object.</param>
    /// <param name="imageOptions">The image and user data options.</param>
    /// <param name="enableImageTypes">Enable image types.</param>
    /// <returns>Modified DtoOptions object.</returns>
    internal static DtoOptions AddAdditionalDtoOptions(
        this DtoOptions dtoOptions,
        ImageOptions imageOptions,
        IReadOnlyList<ImageType> enableImageTypes)
    {
        dtoOptions.EnableImages = imageOptions.EnableImages ?? true;

        if (imageOptions.ImageTypeLimit.HasValue)
        {
            dtoOptions.ImageTypeLimit = imageOptions.ImageTypeLimit.Value;
        }

        if (imageOptions.EnableUserData.HasValue)
        {
            dtoOptions.EnableUserData = imageOptions.EnableUserData.Value;
        }

        if (enableImageTypes.Count != 0)
        {
            dtoOptions.ImageTypes = enableImageTypes;
        }

        return dtoOptions;
    }

    /// <summary>
    /// The image and user data options of a request.
    /// </summary>
    /// <param name="EnableImages">Enable images.</param>
    /// <param name="EnableUserData">Enable user data.</param>
    /// <param name="ImageTypeLimit">Image type limit.</param>
    internal readonly record struct ImageOptions(bool? EnableImages, bool? EnableUserData, int? ImageTypeLimit);
}
