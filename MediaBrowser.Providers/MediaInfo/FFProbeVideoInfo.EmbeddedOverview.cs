#pragma warning disable CA1068, CS1591

using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Providers.MediaInfo
{
    public partial class FFProbeVideoInfo
    {
        private static void FillOverview(Video video, Model.MediaInfo.MediaInfo data, bool replaceData)
        {
            if (IsFieldUnlocked(video, MetadataField.Overview))
            {
                if (string.IsNullOrWhiteSpace(video.Overview) || replaceData)
                {
                    video.Overview = data.Overview;
                }
            }
        }
    }
}
