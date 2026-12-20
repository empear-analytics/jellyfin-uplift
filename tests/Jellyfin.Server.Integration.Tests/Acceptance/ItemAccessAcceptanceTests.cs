using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Server.Integration.Tests;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Single items as users with limits see them: which movies a user with a maximum rating (and
/// sub-rating), or with only some tags allowed, may open; who may delete what, by library; what
/// deleting a movie that shares its folder takes with it; and what extras and the second part of
/// a movie take from the movie, before and after its details change.
/// </summary>
public sealed class ItemAccessAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ItemAccess";

    private readonly AcceptanceApplicationFactory _factory;

    public ItemAccessAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ItemAccess_MatchesRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "itemaccess-" + Path.GetFileName(_factory.Root));
        var movies = Path.Combine(root, "movies");

        void Movie(string folder, string name, string rating, string tag, string extra = "")
        {
            OfflineLibraries.Write(movies, $"{folder}/{name}.mkv");
            OfflineLibraries.Write(movies, $"{folder}/{name}.nfo", $"<movie><title>{name.Replace(" (2001)", string.Empty, StringComparison.Ordinal)}</title><year>2001</year><mpaa>{rating}</mpaa><tag>{tag}</tag>{extra}</movie>");
        }

        const string Details = "<genre>Drama</genre><studio>Owner Studio</studio><country>Sweden</country><rating>7.5</rating><criticrating>80</criticrating><plot>The owner's plot.</plot><premiered>2001-02-03</premiered><customrating>Owner Custom</customrating>";
        Movie("Family Film (2001)", "Family Film (2001)", "PG", "family", Details);
        OfflineLibraries.Write(movies, "Family Film (2001)/trailers/Teaser.mkv");
        OfflineLibraries.Write(movies, "Family Film (2001)/extras/Making Of.mkv");
        Movie("Gentle Show Film (2001)", "Gentle Show Film (2001)", "TV-PG", "family");
        Movie("Violent Show Film (2001)", "Violent Show Film (2001)", "TV-PG-V", "family");
        Movie("Teen Film (2001)", "Teen Film (2001)", "PG-13", "teen");
        Movie("Adult Film (2001)", "Adult Film (2001)", "R", "adult");
        Movie("Odd Film (2001)", "Odd Film (2001)", "XYZ-99", "family");
        OfflineLibraries.Write(movies, "Two Part (2001)/Two Part (2001) cd1.mkv");
        OfflineLibraries.Write(movies, "Two Part (2001)/Two Part (2001) cd2.mkv");
        OfflineLibraries.Write(movies, "Two Part (2001)/movie.nfo", $"<movie><title>Two Part</title><year>2001</year><mpaa>PG</mpaa>{Details}</movie>");
        Movie("Shared", "Loose One (2001)", "PG", "family");
        OfflineLibraries.Write(movies, "Shared/Loose One (2001)-poster.jpg", "not really a picture");
        Movie("Shared", "Loose Two (2001)", "PG", "family");
        await OfflineLibraries.AddAsync(_factory, admin, "Access Movies", "movies", movies);

        var other = Path.Combine(root, "other");
        Movie2(other);
        await OfflineLibraries.AddAsync(_factory, admin, "Access Other", "movies", other);
        await _factory.ScanLibraryAsync();

        var libraries = JsonNode.Parse(await admin.GetStringAsync("/Library/VirtualFolders", token))!.AsArray();
        string Library(string name) => libraries.First(l => l!["Name"]!.GetValue<string>() == name)!["ItemId"]!.GetValue<string>();
        var adminId = JsonNode.Parse(await admin.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var all = JsonNode.Parse(await admin.GetStringAsync($"/Items?userId={adminId}&recursive=true&includeItemTypes=Movie&sortBy=SortName", token))!["Items"]!.AsArray()
            .Select(m => (Name: m!["Name"]!.GetValue<string>(), Id: m["Id"]!.GetValue<string>())).ToList();
        recorder.Note("movies: " + string.Join(", ", all.Select(m => m.Name)));

        async Task<(string Id, HttpClient Client)> UserAsync(string name, Action<JsonObject> policy)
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

            var header = $"MediaBrowser Client=\"Jellyfin Acceptance\", DeviceId=\"access-{name}\", Device=\"{name}\", Version=\"10.8.0\"";
            using var anonymous = _factory.CreateClient();
            anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header);
            using var login = await anonymous.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), new StringContent($$"""{"Username":"{{name}}","Pw":"{{name}}-secret"}""", Encoding.UTF8, "application/json"), token);
            var accessToken = JsonNode.Parse(await login.Content.ReadAsStringAsync(token))!["AccessToken"]!.GetValue<string>();
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header + $", Token={accessToken}");
            return (id, client);
        }

        var kid = await UserAsync("Kid", p =>
        {
            p["MaxParentalRating"] = 10;
            p["MaxParentalSubRating"] = 0;
        });
        var tagged = await UserAsync("Tagged", p => p["AllowedTags"] = new JsonArray("family"));
        var deleter = await UserAsync("Deleter", p =>
        {
            p["EnableContentDeletion"] = false;
            p["EnableContentDeletionFromFolders"] = new JsonArray(Library("Access Movies"));
        });
        var keeper = await UserAsync("Keeper", p => p["EnableContentDeletion"] = false);

        foreach (var (name, (id, client)) in new[] { ("Kid", kid), ("Tagged", tagged), ("Deleter", deleter), ("Keeper", keeper) })
        {
            var opened = new System.Collections.Generic.List<string>();
            foreach (var movie in all)
            {
                using var response = await client.GetAsync(new Uri($"/Items/{movie.Id}?userId={id}", UriKind.Relative), token);
                if (response.IsSuccessStatusCode)
                {
                    var item = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!;
                    opened.Add(item["CanDelete"]?.GetValue<bool>() == true ? movie.Name + " (may delete)" : movie.Name);
                }
            }

            recorder.Note($"{name} may open: {string.Join(", ", opened)}");
        }

        recorder.Note("-- deleting");
        async Task DeleteAsync(string title, HttpClient client, string name)
        {
            using var response = await client.DeleteAsync(new Uri($"/Items/{all.First(m => m.Name == name).Id}", UriKind.Relative), token);
            recorder.Note($"{title}: {(int)response.StatusCode}");
        }

        await DeleteAsync("Keeper deletes Loose Two", keeper.Client, "Loose Two");
        await DeleteAsync("Deleter deletes the movie in the other library", deleter.Client, "Elsewhere Film");
        await DeleteAsync("Deleter deletes Loose One", deleter.Client, "Loose One");
        recorder.Note("files left in the shared folder: " + string.Join(", ", Directory.EnumerateFiles(Path.Combine(movies, "Shared")).Select(Path.GetFileName).Order(StringComparer.Ordinal)));

        recorder.Note("-- what extras and parts take from the movie");
        async Task NoteOwnedAsync(string title)
        {
            recorder.Note($"- {title}");
            const string Fields = "fields=Genres,Studios,ProductionLocations,Overview,CustomRating";
            static string Describe(JsonNode item)
                => $"{item["Name"]}: genres {string.Join("+", item["Genres"]!.AsArray().Select(g => g!.GetValue<string>()))}, studios {string.Join("+", item["Studios"]!.AsArray().Select(s => s!["Name"]!.GetValue<string>()))}, "
                    + $"countries {string.Join("+", item["ProductionLocations"]?.AsArray().Select(c => c!.GetValue<string>()) ?? [])}, rating {item["OfficialRating"]?.ToString() ?? "-"}/{item["CustomRating"]?.ToString() ?? "-"}, "
                    + $"community {item["CommunityRating"]?.ToString() ?? "-"}, critic {item["CriticRating"]?.ToString() ?? "-"}, year {item["ProductionYear"]?.ToString() ?? "-"}, premiere {item["PremiereDate"]?.ToString() ?? "-"}, overview {item["Overview"]?.ToString() ?? "-"}";
            var family = JsonNode.Parse(await admin.GetStringAsync($"/Items?userId={adminId}&recursive=true&includeItemTypes=Movie&searchTerm=Family&{Fields}", token))!["Items"]![0]!;
            recorder.Note($"movie: {Describe(family)}");
            foreach (var path in new[] { "LocalTrailers", "SpecialFeatures" })
            {
                foreach (var extra in JsonNode.Parse(await admin.GetStringAsync($"/Items/{family["Id"]}/{path}?userId={adminId}", token))!.AsArray().OrderBy(e => e!["Name"]!.GetValue<string>(), StringComparer.Ordinal))
                {
                    var full = JsonNode.Parse(await admin.GetStringAsync($"/Items/{extra!["Id"]}?userId={adminId}&{Fields}", token))!;
                    recorder.Note($"{path}: {Describe(full)}");
                }
            }

            var twoPartItem = JsonNode.Parse(await admin.GetStringAsync($"/Items?userId={adminId}&recursive=true&includeItemTypes=Movie&searchTerm=Two%20Part&{Fields}", token))!["Items"]![0]!;
            recorder.Note($"movie: {Describe(twoPartItem)}");
            var twoPart = twoPartItem["Id"]!.GetValue<string>();
            foreach (var part in JsonNode.Parse(await admin.GetStringAsync($"/Videos/{twoPart}/AdditionalParts?userId={adminId}", token))!["Items"]!.AsArray())
            {
                var full = JsonNode.Parse(await admin.GetStringAsync($"/Items/{part!["Id"]}?userId={adminId}&{Fields}", token))!;
                recorder.Note($"part: {Describe(full)}");
            }
        }

        await NoteOwnedAsync("after the first scan");

        const string Changed = "<genre>Comedy</genre><genre>Family</genre><studio>New Studio</studio><country>Norway</country><rating>6</rating><criticrating>55</criticrating><plot>The changed plot.</plot><premiered>2002-03-04</premiered>";
        foreach (var nfo in new[] { "Family Film (2001)/Family Film (2001).nfo", "Two Part (2001)/movie.nfo" })
        {
            var path = Path.Combine(movies, nfo);
            var title = nfo.StartsWith("Family", StringComparison.Ordinal) ? "Family Film" : "Two Part";
            await File.WriteAllTextAsync(path, $"<movie><title>{title}</title><year>2002</year><mpaa>TV-PG</mpaa>{Changed}</movie>", token);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        }

        await _factory.ScanLibraryAsync();
        await NoteOwnedAsync("after the movies' details change");

        foreach (var name in new[] { "Family", "Two%20Part" })
        {
            var id = JsonNode.Parse(await admin.GetStringAsync($"/Items?userId={adminId}&recursive=true&includeItemTypes=Movie&searchTerm={name}", token))!["Items"]![0]!["Id"]!.GetValue<string>();
            await _factory.WhileRefreshingAsync(async () =>
            {
                using var response = await admin.PostAsync(new Uri($"/Items/{id}/Refresh?metadataRefreshMode=FullRefresh&imageRefreshMode=None", UriKind.Relative), null, token);
                recorder.Note($"full refresh of {Uri.UnescapeDataString(name)}: {(int)response.StatusCode}");
            });
        }

        await NoteOwnedAsync("after a full refresh of the movies");

        recorder.Verify(Suite, "flow-item-access");
    }

    private static void Movie2(string other)
    {
        OfflineLibraries.Write(other, "Elsewhere Film (2001)/Elsewhere Film (2001).mkv");
        OfflineLibraries.Write(other, "Elsewhere Film (2001)/Elsewhere Film (2001).nfo", "<movie><title>Elsewhere Film</title><year>2001</year><mpaa>PG</mpaa><tag>family</tag></movie>");
    }
}
