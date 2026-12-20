using System;
using System.Text.RegularExpressions;

namespace Emby.Naming.Book
{
    /// <summary>
    /// Helper class to retrieve basic metadata from a book filename.
    /// </summary>
    public static partial class BookFileNameParser
    {
        private const string NameMatchGroup = "name";
        private const string IndexMatchGroup = "index";
        private const string YearMatchGroup = "year";
        private const string SeriesNameMatchGroup = "seriesName";

        private static readonly Regex[] _nameMatches =
        [
            // seriesName (seriesYear) #index (of count) (year) where only seriesName and index are required
            new Regex(@"^(?<seriesName>.+?)((\s\((?<seriesYear>[0-9]{4})\))?)\s#(?<index>[0-9]+)(?:\.0)?((\s\(of\s(?<count>[0-9]+)\))?)((\s\((?<year>[0-9]{4})\))?)$"),
            new Regex(@"^(?<name>.+?)\s\((?<seriesName>.+?),\s#(?<index>[0-9]+)\)(?:\.0)?((\s\((?<year>[0-9]{4})\))?)$"),
            new Regex(@"^(?<index>[0-9]+)(?:\.0)?\s\-\s(?<name>.+?)((\s\((?<year>[0-9]{4})\))?)$"),
            new Regex(@"(?<name>.*)\((?<year>[0-9]{4})\)"),
            // last resort matches the whole string as the name
            new Regex(@"(?<name>.*)")
        ];

        [GeneratedRegex(@"^(?<name>.+?)(\sv(?<volume>[0-9]+))?(\sc(?<chapter>[0-9]+))?$")]
        private static partial Regex ComicRegex();

        /// <summary>
        /// Parse a filename name to retrieve the book name, series name, index, and year.
        /// </summary>
        /// <param name="name">Book filename to parse for information.</param>
        /// <returns>Returns <see cref="BookFileNameParserResult"/> object.</returns>
        public static BookFileNameParserResult Parse(string? name)
        {
            var result = new BookFileNameParserResult();

            if (name == null)
            {
                return result;
            }

            foreach (var regex in _nameMatches)
            {
                var match = regex.Match(name);

                if (!match.Success)
                {
                    continue;
                }

                FillFromMatch(match, result);

                break;
            }

            return result;
        }

        private static void FillFromMatch(Match match, BookFileNameParserResult result)
        {
            if (match.Groups.TryGetValue(NameMatchGroup, out Group? nameGroup) && nameGroup.Success)
            {
                FillFromNameGroup(nameGroup, result);
            }

            if (TryGetIntGroup(match, IndexMatchGroup, out var index))
            {
                result.Index = index;
            }

            if (TryGetIntGroup(match, YearMatchGroup, out var year))
            {
                result.Year = year;
            }

            if (match.Groups.TryGetValue(SeriesNameMatchGroup, out Group? seriesGroup) && seriesGroup.Success)
            {
                result.SeriesName = seriesGroup.Value.Trim();
            }
        }

        private static bool TryGetIntGroup(Match match, string groupName, out int value)
        {
            value = default;
            return match.Groups.TryGetValue(groupName, out Group? group) && group.Success && int.TryParse(group.Value, out value);
        }

        private static bool TryGetIntSpanGroup(Match match, string groupName, out int value)
        {
            value = default;
            return match.Groups.TryGetValue(groupName, out Group? group) && group.Success && int.TryParse(group.ValueSpan, out value);
        }

        private static void FillFromNameGroup(Group nameGroup, BookFileNameParserResult result)
        {
            var comicMatch = ComicRegex().Match(nameGroup.Value.Trim());

            if (comicMatch.Success)
            {
                if (TryGetIntSpanGroup(comicMatch, "volume", out var volume))
                {
                    result.ParentIndex = volume;
                }

                if (TryGetIntSpanGroup(comicMatch, "chapter", out var chapter))
                {
                    result.Index = chapter;
                }
            }

            result.Name = nameGroup.ValueSpan.Trim().ToString();
        }
    }
}
