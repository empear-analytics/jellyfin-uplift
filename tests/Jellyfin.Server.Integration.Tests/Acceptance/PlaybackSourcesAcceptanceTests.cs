using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The media sources PlaybackInfo offers for a movie with several versions, one of them a stream
/// from a remote address: their order, for each version asked for and each bitrate limit, with and
/// without a device profile; what a user who may not transcode, and a user whose remote sources
/// must be transcoded, are offered; and the answers for a version and a live stream that are not
/// there.
/// </summary>
public sealed class PlaybackSourcesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "PlaybackSources";

    private readonly AcceptanceApplicationFactory _factory;

    public PlaybackSourcesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PlaybackSources_MatchRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var adminId = JsonNode.Parse(await admin.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "playbacksources-" + Path.GetFileName(_factory.Root));
        OfflineLibraries.Write(root, "Multi Cut (2001)/Multi Cut (2001) - 1080p.mkv");
        OfflineLibraries.Write(root, "Multi Cut (2001)/Multi Cut (2001) - 720p.mkv");
        OfflineLibraries.Write(root, "Multi Cut (2001)/Multi Cut (2001) - Remote.strm", "http://upstream.acceptance.test/files/remote-cut.mkv");
        OfflineLibraries.Write(root, "Lone Cut (2001)/Lone Cut (2001).mkv");
        OfflineLibraries.Write(root, "Far Cut (2001)/Far Cut (2001).strm", "http://upstream.acceptance.test/files/far-cut.mkv");
        await OfflineLibraries.AddAsync(_factory, admin, "Source Movies", "movies", root);
        await _factory.ScanLibraryAsync();

        async Task<string> MovieAsync(string name)
            => JsonNode.Parse(await admin.GetStringAsync($"/Items?userId={adminId}&recursive=true&includeItemTypes=Movie&searchTerm={Uri.EscapeDataString(name)}", token))!["Items"]![0]!["Id"]!.GetValue<string>();
        var multi = await MovieAsync("Multi Cut");
        var lone = await MovieAsync("Lone Cut");
        var far = await MovieAsync("Far Cut");
        var sources = JsonNode.Parse(await admin.GetStringAsync($"/Items/{multi}?userId={adminId}", token))!["MediaSources"]!.AsArray();
        recorder.Note("versions of Multi Cut: " + string.Join(", ", sources.Select(s => $"{s!["Name"]} ({s["Protocol"]})")));
        string Version(string name) => sources.First(s => s!["Name"]!.GetValue<string>().Contains(name, StringComparison.Ordinal))!["Id"]!.GetValue<string>();

        async Task<string> UserAsync(string name, Action<JsonObject> policy)
        {
            string id;
            using (var response = await admin.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent($$"""{"Name":"{{name}}","Password":"{{name}}-secret"}""", Encoding.UTF8, "application/json"), token))
            {
                id = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
            }

            var current = JsonNode.Parse(await admin.GetStringAsync($"/Users/{id}", token))!["Policy"]!.AsObject();
            policy(current);
            using (await admin.PostAsync(new Uri($"/Users/{id}/Policy", UriKind.Relative), new StringContent(current.ToJsonString(), Encoding.UTF8, "application/json"), token))
            {
            }

            return id;
        }

        var noTranscode = await UserAsync("No Transcode", p =>
        {
            p["EnableAudioPlaybackTranscoding"] = false;
            p["EnableVideoPlaybackTranscoding"] = false;
            p["EnablePlaybackRemuxing"] = false;
        });
        var forceRemote = await UserAsync("Force Remote", p => p["ForceRemoteSourceTranscoding"] = true);
        var chrome = JsonNode.Parse(await File.ReadAllTextAsync(ProfilePath("Chrome"), token))!;

        async Task NoteAsync(string title, string item, string query, Action<JsonObject>? body = null, bool profile = true)
        {
            var json = new JsonObject();
            if (profile)
            {
                json["DeviceProfile"] = chrome.DeepClone();
            }

            body?.Invoke(json);
            using var response = await admin.PostAsync(new Uri($"/Items/{item}/PlaybackInfo?{query}", UriKind.Relative), new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json"), token);
            if (!response.IsSuccessStatusCode)
            {
                recorder.Note($"{title}: {(int)response.StatusCode}");
                return;
            }

            var info = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!;
            static string Describe(JsonNode s)
            {
                var url = s["TranscodingUrl"]?.GetValue<string>();
                var flags = string.Join("+", new[] { "SupportsDirectPlay", "SupportsDirectStream", "SupportsTranscoding" }.Where(f => s[f]?.GetValue<bool>() == true).Select(f => f.Replace("Supports", string.Empty, StringComparison.Ordinal)));
                var copy = url is null ? string.Empty : string.Concat(new[] { "allowVideoStreamCopy=false", "allowAudioStreamCopy=false", "alwaysBurnInSubtitleWhenTranscoding=true" }.Where(c => url.Contains(c, StringComparison.Ordinal)).Select(c => " " + c));
                return $"{s["Name"]} [{(flags.Length == 0 ? "nothing" : flags)}]{(url is null ? string.Empty : $" transcodes to {s["TranscodingContainer"]}{copy}")}";
            }

            var listed = info["MediaSources"]!.AsArray().Select(s => Describe(s!));
            recorder.Note($"{title}: {(info["ErrorCode"] is null ? string.Empty : $"error {info["ErrorCode"]}; ")}{string.Join(" | ", listed)}");
        }

        recorder.Note("-- the administrator");
        await NoteAsync("Multi Cut", multi, $"userId={adminId}");
        await NoteAsync("Multi Cut, without a device profile", multi, $"userId={adminId}", profile: false);
        await NoteAsync("Multi Cut, 720p asked for", multi, $"userId={adminId}", b => b["MediaSourceId"] = Version("720p"));
        await NoteAsync("Multi Cut, the remote version asked for", multi, $"userId={adminId}", b => b["MediaSourceId"] = Version("Remote"));
        await NoteAsync("Multi Cut, an unknown version asked for", multi, $"userId={adminId}&mediaSourceId=0badc0de000040008000000000000001");
        await NoteAsync("Multi Cut, at most 1 Mbit/s", multi, $"userId={adminId}", b => b["MaxStreamingBitrate"] = 1_000_000);
        await NoteAsync("Multi Cut, no direct play or stream", multi, $"userId={adminId}", b =>
        {
            b["EnableDirectPlay"] = false;
            b["EnableDirectStream"] = false;
        });
        await NoteAsync("Multi Cut, no transcoding, no copying", multi, $"userId={adminId}", b =>
        {
            b["EnableTranscoding"] = false;
            b["AllowVideoStreamCopy"] = false;
            b["AllowAudioStreamCopy"] = false;
        });
        await NoteAsync("Lone Cut, burning in subtitles", lone, $"userId={adminId}", b =>
        {
            b["EnableDirectPlay"] = false;
            b["AlwaysBurnInSubtitleWhenTranscoding"] = true;
        });
        await NoteAsync("Far Cut", far, $"userId={adminId}");
        await NoteAsync("Lone Cut, an unknown live stream", lone, $"userId={adminId}&liveStreamId=0badc0de000040008000000000000001");

        recorder.Note("-- a user who may not transcode");
        await NoteAsync("Multi Cut", multi, $"userId={noTranscode}");
        await NoteAsync("Lone Cut, no direct play", lone, $"userId={noTranscode}", b => b["EnableDirectPlay"] = false);

        recorder.Note("-- a user whose remote sources are transcoded");
        await NoteAsync("Multi Cut", multi, $"userId={forceRemote}");
        await NoteAsync("Far Cut", far, $"userId={forceRemote}");
        await NoteAsync("Far Cut, burning in subtitles", far, $"userId={forceRemote}", b => b["AlwaysBurnInSubtitleWhenTranscoding"] = true);

        recorder.Verify(Suite, "flow-playback-sources");
    }

    private static string ProfilePath(string profile, [CallerFilePath] string callerPath = "")
        => Path.Join(Path.GetDirectoryName(callerPath), "..", "..", "Jellyfin.Model.Tests", "Test Data", "DeviceProfile-" + profile + ".json");
}
