using System;
using System.Xml;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Extensions;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.XbmcMetadata.Parsers
{
    public partial class BaseNfoParser<T>
        where T : BaseItem
    {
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
                    default:
                        ReadVideoSizeElement(reader, video);
                        break;
                }
            }
        }

        private static void ReadVideoSizeElement(XmlReader reader, Video video)
        {
            switch (reader.Name)
            {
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
    }
}
