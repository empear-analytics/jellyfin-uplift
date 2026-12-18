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

                ReadStreamDetailsElement(reader, item);
            }
        }

        private void ReadStreamDetailsElement(XmlReader reader, T item)
        {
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
    }
}
