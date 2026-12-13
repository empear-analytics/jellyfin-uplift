using System;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Filters that contradict each other: folders and not folders, played and unplayed, liked and
/// disliked, each pair in both orders, on the items, artists, album artists and channels routes;
/// beside them, filters that do not contradict each other, a filter given twice, and an unknown
/// filter. One movie is played, a favourite and liked. Recorded: the status of each request and, for
/// those that succeed, how many items come back.
/// </summary>
public sealed class FilterConflictsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "FilterConflicts";

    private readonly AcceptanceApplicationFactory _factory;

    public FilterConflictsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task FilterConflicts_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = library.UserId;
        var movie = library.Movies[0].Id;

        await recorder.SendAsync(HttpMethod.Post, $"/UserPlayedItems/{movie:N}?userId={user:N}");
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{user:N}/Items/{movie:N}/UserData", JsonSerializer.Serialize(new { IsFavorite = true, Likes = true }));

        var routes = new[]
        {
            ("items", $"/Items?userId={user:N}&recursive=true&includeItemTypes=Movie&enableImages=false&filters="),
            ("artists", $"/Artists?userId={user:N}&enableImages=false&filters="),
            ("album artists", $"/Artists/AlbumArtists?userId={user:N}&enableImages=false&filters="),
            ("channels", $"/Channels/Items/Latest?userId={user:N}&filters="),
        };
        var filters = new[]
        {
            "IsFolder,IsNotFolder", "IsNotFolder,IsFolder",
            "IsPlayed,IsUnplayed", "IsUnplayed,IsPlayed",
            "Likes,Dislikes", "Dislikes,Likes",
            "IsPlayed,IsFavorite,Likes", "IsPlayed,IsPlayed", "IsFavoriteOrLikes,IsResumable", "NoSuchFilter",
        };

        foreach (var (label, route) in routes)
        {
            recorder.Note($"-- {label}");
            foreach (var filter in filters)
            {
                using var response = await client.GetAsync(new Uri(route + filter, UriKind.Relative), token);
                var shown = ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (response.IsSuccessStatusCode)
                {
                    var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(token));
                    shown += $", {body?["TotalRecordCount"] ?? body?["Items"]?.AsArray().Count.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"} items";
                }

                recorder.Note($"{filter}: {shown}");
            }
        }

        await recorder.SendAsync(HttpMethod.Delete, $"/UserPlayedItems/{movie:N}?userId={user:N}");
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{user:N}/Items/{movie:N}/UserData", JsonSerializer.Serialize(new { IsFavorite = false, Likes = (bool?)null }));
        recorder.Verify(Suite, "flow-filter-conflicts");
    }
}
