using Jellyfin.Data.Enums;

namespace MediaBrowser.Providers.Books.OpenPackagingFormat
{
    public partial class OpfReader<TCategoryName>
    {
        private PersonKind GetRole(string? role)
        {
            switch (role)
            {
                case "arr":
                    return PersonKind.Arranger;
                case "art":
                    return PersonKind.Artist;
                case "aut":
                case "aqt":
                case "aft":
                case "aui":
                    return PersonKind.Author;
                default:
                    return GetEditorialRole(role);
            }
        }

        private static PersonKind GetEditorialRole(string? role)
        {
            switch (role)
            {
                case "edt":
                    return PersonKind.Editor;
                case "ill":
                    return PersonKind.Illustrator;
                case "lyr":
                    return PersonKind.Lyricist;
                case "mus":
                    return PersonKind.AlbumArtist;
                default:
                    return GetNarrationRole(role);
            }
        }

        private static PersonKind GetNarrationRole(string? role)
        {
            switch (role)
            {
                case "nrt":
                    return PersonKind.Narrator;
                case "oth":
                    return PersonKind.Unknown;
                case "trl":
                    return PersonKind.Translator;
                default:
                    return PersonKind.Author;
            }
        }
    }
}
