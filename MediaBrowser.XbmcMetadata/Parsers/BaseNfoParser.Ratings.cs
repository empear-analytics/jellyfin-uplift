using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Xml;
using MediaBrowser.Controller.Entities;

namespace MediaBrowser.XbmcMetadata.Parsers
{
    public partial class BaseNfoParser<T>
        where T : BaseItem
    {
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

        private static bool IsCommunityRatingInRange(string communityRatingText, out float communityRatingValue)
        {
            return float.TryParse(communityRatingText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out communityRatingValue)
            && communityRatingValue >= 0 && communityRatingValue <= 10;
        }
    }
}
