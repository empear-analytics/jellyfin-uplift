#nullable disable
#pragma warning disable CS1591

using MediaBrowser.Model.Entities;

namespace MediaBrowser.Model.Dto
{
    public partial class MediaSourceInfo
    {
        public MediaStream GetDefaultAudioStream(int? defaultIndex)
        {
            if (defaultIndex.HasValue && defaultIndex != -1)
            {
                var val = defaultIndex.Value;

                foreach (var i in MediaStreams)
                {
                    if (i.Type == MediaStreamType.Audio && i.Index == val)
                    {
                        return i;
                    }
                }
            }

            return GetFlaggedOrFirstAudioStream();
        }

        private MediaStream GetFlaggedOrFirstAudioStream()
        {
            foreach (var i in MediaStreams)
            {
                if (i.Type == MediaStreamType.Audio && i.IsDefault)
                {
                    return i;
                }
            }

            return GetFirstAudioStream();
        }

        private MediaStream GetFirstAudioStream()
        {
            foreach (var i in MediaStreams)
            {
                if (i.Type == MediaStreamType.Audio)
                {
                    return i;
                }
            }

            return null;
        }
    }
}
