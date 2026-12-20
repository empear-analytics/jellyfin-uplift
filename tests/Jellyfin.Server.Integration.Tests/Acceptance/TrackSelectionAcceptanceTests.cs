using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for which audio and subtitle tracks the server picks by default when a user
/// plays a movie: by the user's preferred languages, their subtitle mode, the movie's original
/// language, the tracks marked default, forced or original, and the tracks the user chose last.
/// </summary>
/// <remarks>
/// A class of its own, on the shared library, whose first two movies get tracks of their own;
/// the first is French in its original language. Each case sets the administrator's playback
/// settings and notes the choice from the movie's playback info. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class TrackSelectionAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "TrackSelection";

    private static readonly SemaphoreSlim _lock = new(1, 1);
    private static readonly HashSet<AcceptanceApplicationFactory> _prepared = [];

    private readonly AcceptanceApplicationFactory _factory;

    public TrackSelectionAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task DefaultTracks_MatchRecording()
    {
        var library = await PrepareAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = library.UserId.ToString("N");
        var original = JsonNode.Parse(await client.GetStringAsync($"/Users/{user}", TestContext.Current.CancellationToken))!["Configuration"]!.AsObject();
        var french = library.Movies[0].Id.ToString("N");
        var plain = library.Movies[1].Id.ToString("N");

        async Task Case(string name, object settings, params string[] movies)
        {
            var configuration = original.DeepClone().AsObject();
            foreach (var (key, value) in JsonSerializer.SerializeToNode(settings)!.AsObject())
            {
                configuration[key] = value?.DeepClone();
            }

            using (var response = await client.PostAsync($"/Users/Configuration?userId={user}", new StringContent(configuration.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken))
            {
                response.EnsureSuccessStatusCode();
            }

            foreach (var movie in movies.Length > 0 ? movies : [french, plain])
            {
                var info = JsonNode.Parse(await client.GetStringAsync($"/Items/{movie}/PlaybackInfo?userId={user}", TestContext.Current.CancellationToken))!;
                var source = info["MediaSources"]![0]!;
                var scores = string.Join(" ", source["MediaStreams"]!.AsArray().Where(s => s!["Type"]!.ToString() == "Subtitle").Select(s => $"{s!["Index"]}:{s["Score"]?.ToString() ?? "-"}"));
                recorder.Note($"{name} | {(movie == french ? "French original" : "no original language")}: audio {source["DefaultAudioStreamIndex"]?.ToString() ?? "none"} ({source["DefaultAudioIndexSource"]}), subtitle {source["DefaultSubtitleStreamIndex"]?.ToString() ?? "none"}, subtitle scores {scores}");
            }
        }

        await Case("defaults", new { });
        await Case("prefer Swedish audio", new { AudioLanguagePreference = "swe" });
        await Case("prefer Swedish audio, not the default track", new { AudioLanguagePreference = "swe", PlayDefaultAudioTrack = false });
        await Case("prefer an unknown audio language", new { AudioLanguagePreference = "xx", PlayDefaultAudioTrack = false });
        await Case("prefer 'sv', a two-letter code", new { AudioLanguagePreference = "sv", PlayDefaultAudioTrack = false });
        await Case("prefer the original language", new { AudioLanguagePreference = "OriginalLanguage" });
        await Case("prefer the original language, not the default track", new { AudioLanguagePreference = "OriginalLanguage", PlayDefaultAudioTrack = false });
        foreach (var mode in new[] { "Default", "Always", "OnlyForced", "None", "Smart" })
        {
            await Case($"subtitles {mode}", new { SubtitleMode = mode });
            await Case($"subtitles {mode}, prefer English", new { SubtitleMode = mode, SubtitleLanguagePreference = "eng" });
            await Case($"subtitles {mode}, prefer Swedish, Swedish audio", new { SubtitleMode = mode, SubtitleLanguagePreference = "swe", AudioLanguagePreference = "swe", PlayDefaultAudioTrack = false });
        }

        recorder.Note("-- the tracks the user chose last time");
        async Task Choose(int audio, int subtitle)
        {
            foreach (var (url, body) in new[]
            {
                ("/Sessions/Playing", JsonSerializer.Serialize(new { ItemId = Guid.Parse(french), PositionTicks = 0, AudioStreamIndex = audio, SubtitleStreamIndex = subtitle })),
                ("/Sessions/Playing/Progress", JsonSerializer.Serialize(new { ItemId = Guid.Parse(french), PositionTicks = 10000000, AudioStreamIndex = audio, SubtitleStreamIndex = subtitle })),
                ("/Sessions/Playing/Stopped", JsonSerializer.Serialize(new { ItemId = Guid.Parse(french), PositionTicks = 20000000 }))
            })
            {
                using var response = await client.PostAsync(url, new StringContent(body, System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
                response.EnsureSuccessStatusCode();
            }
        }

        await Case("remember choices", new { RememberAudioSelections = true, RememberSubtitleSelections = true }, french);
        await Choose(3, 6);
        await Case("chose Swedish audio and French subtitles, remembered", new { RememberAudioSelections = true, RememberSubtitleSelections = true }, french);
        await Case("chose them, not remembered", new { RememberAudioSelections = false, RememberSubtitleSelections = false }, french);
        await Case("chose them, subtitles off", new { RememberAudioSelections = true, RememberSubtitleSelections = true, SubtitleMode = "None" }, french);
        await Case("chose a full subtitle track, only forced subtitles", new { RememberAudioSelections = true, RememberSubtitleSelections = true, SubtitleMode = "OnlyForced" }, french);
        await Choose(2, -1);
        await Case("chose French audio and no subtitles, remembered", new { RememberAudioSelections = true, RememberSubtitleSelections = true }, french);
        await Choose(9, 99);
        await Case("chose tracks that do not exist, remembered", new { RememberAudioSelections = true, RememberSubtitleSelections = true }, french);

        await recorder.SendAsync(HttpMethod.Get, $"/Items/{french}/PlaybackInfo?userId={user}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{french}/PlaybackInfo?userId={user}&audioStreamIndex=3&subtitleStreamIndex=7");
        using (var response = await client.PostAsync($"/Users/Configuration?userId={user}", new StringContent(original.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken))
        {
            response.EnsureSuccessStatusCode();
        }

        recorder.Verify(Suite, "flow-default-tracks");
    }

    /// <summary>
    /// Gives the first two movies of the shared library tracks, and the first an original
    /// language, once per server.
    /// </summary>
    private async Task<AcceptanceLibrary> PrepareAsync()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        await _lock.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (!_prepared.Add(_factory))
            {
                return library;
            }

            var streams = _factory.Services.GetRequiredService<IMediaStreamRepository>();
            static MediaStream Audio(int index, string language, bool isDefault = false, bool isOriginal = false)
                => new() { Index = index, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, Language = language, IsDefault = isDefault, IsOriginal = isOriginal };
            static MediaStream Subtitle(int index, string language, bool isDefault = false, bool isForced = false, bool isExternal = false, bool isHearingImpaired = false)
                => new() { Index = index, Type = MediaStreamType.Subtitle, Codec = "srt", Language = language, IsDefault = isDefault, IsForced = isForced, IsExternal = isExternal, IsHearingImpaired = isHearingImpaired };
            List<MediaStream> tracks =
            [
                new() { Index = 0, Type = MediaStreamType.Video, Codec = "h264", Width = 1920, Height = 1080, IsDefault = true },
                Audio(1, "eng", isDefault: true),
                Audio(2, "fre", isOriginal: true),
                Audio(3, "swe"),
                Subtitle(4, "eng"),
                Subtitle(5, "eng", isForced: true),
                Subtitle(6, "fre", isDefault: true),
                Subtitle(7, "swe", isExternal: true),
                Subtitle(8, "eng", isHearingImpaired: true)
            ];
            foreach (var movie in library.Movies.Take(2))
            {
                streams.SaveMediaStreams(movie.Id, tracks, CancellationToken.None);
            }

            library.Movies[0].OriginalLanguage = "fr";
            await library.Movies[0].UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None);
            return library;
        }
        finally
        {
            _lock.Release();
        }
    }
}
