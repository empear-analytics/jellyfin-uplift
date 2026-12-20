using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Emby.Naming.Common;

namespace Emby.Naming.TV
{
    public partial class EpisodePathParser
    {
        private static void FillNamed(string name, Match match, EpisodePathParserResult result)
        {
            if (int.TryParse(match.Groups["seasonnumber"].ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num))
            {
                result.SeasonNumber = num;
            }

            if (int.TryParse(match.Groups["epnumber"].ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out num))
            {
                result.EpisodeNumber = num;
            }

            var endingNumberGroup = match.Groups["endingepnumber"];
            if (endingNumberGroup.Success)
            {
                // Will only set EndingEpisodeNumber if the captured number is not followed by additional numbers
                // or a 'p' or 'i' as what you would get with a pixel resolution specification.
                // It avoids erroneous parsing of something like "series-s09e14-1080p.mkv" as a multi-episode from E14 to E108
                int nextIndex = endingNumberGroup.Index + endingNumberGroup.Length;
                if (nextIndex >= name.Length
                    || !"0123456789iIpP".Contains(name[nextIndex], StringComparison.Ordinal))
                {
                    // A range cannot end before it starts, so a lower number belongs to the episode title rather than to a range.
                    if (int.TryParse(endingNumberGroup.ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out num)
                        && num >= result.EpisodeNumber)
                    {
                        result.EndingEpisodeNumber = num;
                    }
                }
            }

            result.SeriesName = match.Groups["seriesname"].Value;
            result.Success = result.EpisodeNumber.HasValue;
        }

        private void FillAdditional(string path, EpisodePathParserResult info)
        {
            var expressions = _options.MultipleEpisodeExpressions.Where(i => i.IsNamed).ToList();

            if (string.IsNullOrEmpty(info.SeriesName))
            {
                expressions.InsertRange(0, _options.EpisodeExpressions.Where(i => i.IsNamed));
            }

            FillAdditional(path, info, expressions);
        }

        private void FillAdditional(string path, EpisodePathParserResult info, IEnumerable<EpisodeExpression> expressions)
        {
            foreach (var i in expressions)
            {
                var result = Parse(path, i);

                if (!result.Success)
                {
                    continue;
                }

                if (string.IsNullOrEmpty(info.SeriesName))
                {
                    info.SeriesName = result.SeriesName;
                }

                if (!info.EndingEpisodeNumber.HasValue && result.EndingEpisodeNumber >= info.EpisodeNumber)
                {
                    info.EndingEpisodeNumber = result.EndingEpisodeNumber;
                }

                if (IsSeriesAndEpisodeRangeKnown(info))
                {
                    break;
                }
            }
        }

        private static bool IsSeriesAndEpisodeRangeKnown(EpisodePathParserResult info)
        {
            return !string.IsNullOrEmpty(info.SeriesName)
                && (!info.EpisodeNumber.HasValue || info.EndingEpisodeNumber.HasValue);
        }

        private void FillExtendedInfo(string path, EpisodePathParserResult result)
        {
            FillAdditional(path, result);

            if (!string.IsNullOrEmpty(result.SeriesName))
            {
                result.SeriesName = result.SeriesName
                    .Trim()
                    .Trim('_', '.', '-')
                    .Trim();
            }
        }

        private static bool IsExcludedByFilters(EpisodeExpression expression, bool? supportsAbsoluteNumbers, bool? isNamed, bool? isOptimistic)
        {
            if (supportsAbsoluteNumbers.HasValue
                && expression.SupportsAbsoluteEpisodeNumbers != supportsAbsoluteNumbers.Value)
            {
                return true;
            }

            if (isNamed.HasValue && expression.IsNamed != isNamed.Value)
            {
                return true;
            }

            if (isOptimistic.HasValue && expression.IsOptimistic != isOptimistic.Value)
            {
                return true;
            }

            return false;
        }
    }
}
