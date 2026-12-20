using System;
using System.Globalization;
using System.Text.RegularExpressions;
using Emby.Naming.Common;

namespace Emby.Naming.TV
{
    public partial class EpisodePathParser
    {
        private static void FillNumbered(Match match, EpisodePathParserResult result)
        {
            if (int.TryParse(match.Groups[1].ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num))
            {
                result.SeasonNumber = num;
            }

            if (int.TryParse(match.Groups[2].ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out num))
            {
                result.EpisodeNumber = num;
            }

            result.Success = result.EpisodeNumber.HasValue;
        }

        private static void FillByDate(Match match, EpisodeExpression expression, EpisodePathParserResult result)
        {
            DateTime date;
            if (expression.DateTimeFormats.Length > 0)
            {
                if (DateTime.TryParseExact(
                    match.Groups[0].ValueSpan,
                    expression.DateTimeFormats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out date))
                {
                    result.Year = date.Year;
                    result.Month = date.Month;
                    result.Day = date.Day;
                    result.Success = true;
                }
            }
            else if (DateTime.TryParse(match.Groups[0].ValueSpan, CultureInfo.InvariantCulture, out date))
            {
                result.Year = date.Year;
                result.Month = date.Month;
                result.Day = date.Day;
                result.Success = true;
            }

            // TODO: Only consider success if date successfully parsed?
            result.Success = true;
        }

        private static bool IsImplausibleSeasonNumber(EpisodePathParserResult result)
        {
            return (result.SeasonNumber >= 200 && result.SeasonNumber < 1928)
                || result.SeasonNumber > 2500;
        }
    }
}
