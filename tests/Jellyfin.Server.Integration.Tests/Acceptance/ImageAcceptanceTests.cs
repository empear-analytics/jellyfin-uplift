using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for images over HTTP: a user's image, the splash screen, the images of genres,
/// studios, people and artists by name, and the processing options of an item's image, by every
/// route that serves them, for GET and HEAD.
/// </summary>
/// <remarks>
/// A class of its own, as it adds images to the shared library. Image bodies are recorded as
/// "(binary)", with their content type. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class ImageAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Images";
    private const string PngType = "image/png";

    // A 1x1 PNG, base64 encoded, as image uploads are sent.
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private readonly AcceptanceApplicationFactory _factory;

    public ImageAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task UserImages_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var user = library.UserId;
        var unknown = "0badc0de-0000-4000-8000-000000000001";

        await recorder.SendAsync(HttpMethod.Get, $"/UserImage?userId={user}");
        await recorder.SendAsync(HttpMethod.Post, $"/UserImage?userId={user}", Png, PngType);
        await recorder.SendAsync(HttpMethod.Get, $"/UserImage?userId={user}");
        await recorder.SendAsync(HttpMethod.Head, $"/UserImage?userId={user}");
        await recorder.SendAsync(HttpMethod.Get, "/UserImage");
        await recorder.SendAsync(HttpMethod.Get, $"/UserImage?userId={user}&maxWidth=1&format=Png&quality=50");
        await recorder.SendAsync(HttpMethod.Get, $"/Users/{user}/Images/Primary");
        await recorder.SendAsync(HttpMethod.Get, $"/Users/{user}/Images/Primary/0");
        await recorder.SendAsync(HttpMethod.Head, $"/Users/{user}/Images/Primary");
        await recorder.SendAsync(HttpMethod.Head, $"/Users/{user}/Images/Primary/0");
        await recorder.SendAsync(HttpMethod.Get, "/Users/Me");
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{user}/Images/Primary", Png, PngType);
        await recorder.SendAsync(HttpMethod.Post, $"/Users/{user}/Images/Primary/0", Png, PngType);
        await recorder.SendAsync(HttpMethod.Post, $"/UserImage?userId={user}", "not an image", "text/plain");
        await recorder.SendAsync(HttpMethod.Post, $"/UserImage?userId={unknown}", Png, PngType);
        await recorder.SendAsync(HttpMethod.Get, $"/UserImage?userId={unknown}");
        await recorder.SendAsync(HttpMethod.Delete, $"/Users/{user}/Images/Primary/0");
        await recorder.SendAsync(HttpMethod.Get, $"/UserImage?userId={user}");
        await recorder.SendAsync(HttpMethod.Post, $"/UserImage?userId={user}", Png, PngType);
        await recorder.SendAsync(HttpMethod.Delete, $"/Users/{user}/Images/Primary");
        await recorder.SendAsync(HttpMethod.Post, $"/UserImage?userId={user}", Png, PngType);
        await recorder.SendAsync(HttpMethod.Delete, $"/UserImage?userId={user}");
        await recorder.SendAsync(HttpMethod.Delete, $"/UserImage?userId={user}");
        await recorder.SendAsync(HttpMethod.Delete, $"/UserImage?userId={unknown}");
        await recorder.SendAsync(HttpMethod.Get, "/Users/Me");

        var created = await recorder.SendAsync(HttpMethod.Post, "/Users/New", """{"Name":"Pat","Password":"pat-secret"}""");
        var pat = JsonNode.Parse(created)!["Id"]!.GetValue<string>();
        using var anonymous = _factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, AuthHelper.DummyAuthHeader.Replace("69420", "images-pat", StringComparison.Ordinal));
        using var signIn = await anonymous.PostAsync("/Users/AuthenticateByName", new StringContent("""{"Username":"Pat","Pw":"pat-secret"}""", System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
        var token = JsonNode.Parse(await signIn.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["AccessToken"]!.GetValue<string>();
        using var patClient = _factory.CreateClient();
        patClient.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, AuthHelper.DummyAuthHeader.Replace("69420", "images-pat", StringComparison.Ordinal) + ", Token=" + token);
        recorder.SwitchTo(patClient, "Pat, not an administrator");
        await recorder.SendAsync(HttpMethod.Post, "/UserImage", Png, PngType);
        await recorder.SendAsync(HttpMethod.Get, $"/UserImage?userId={pat}");
        await recorder.SendAsync(HttpMethod.Post, $"/UserImage?userId={user}", Png, PngType);
        await recorder.SendAsync(HttpMethod.Delete, $"/UserImage?userId={user}");
        await recorder.SendAsync(HttpMethod.Delete, "/UserImage");
        recorder.SwitchTo(anonymous, "nobody");
        await recorder.SendAsync(HttpMethod.Get, $"/UserImage?userId={pat}");

        recorder.Verify(Suite, "flow-user-images");
    }

    [Fact]
    public async Task Splashscreen_MatchesRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        using var anonymous = _factory.CreateClient();

        await recorder.SendAsync(HttpMethod.Get, "/Branding/Splashscreen");
        await recorder.SendAsync(HttpMethod.Post, "/Branding/Splashscreen", "not an image", "text/plain");
        await recorder.SendAsync(HttpMethod.Post, "/Branding/Splashscreen", Png, PngType);
        await recorder.SendAsync(HttpMethod.Get, "/Branding/Splashscreen");
        await recorder.SendAsync(HttpMethod.Get, "/Branding/Splashscreen?format=Png&tag=t1");
        await recorder.SendAsync(HttpMethod.Get, "/Branding/Configuration");
        var branding = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Get, "/System/Configuration/branding"))!.AsObject();
        recorder.SwitchTo(anonymous, "nobody");
        await recorder.SendAsync(HttpMethod.Get, "/Branding/Splashscreen");

        recorder.SwitchTo(admin, "administrator");
        branding["SplashscreenEnabled"] = !(branding["SplashscreenEnabled"]?.GetValue<bool>() ?? false);
        await recorder.SendAsync(HttpMethod.Post, "/System/Configuration/branding", branding.ToJsonString());
        recorder.SwitchTo(anonymous, "nobody");
        await recorder.SendAsync(HttpMethod.Get, "/Branding/Splashscreen");
        await recorder.SendAsync(HttpMethod.Delete, "/Branding/Splashscreen");

        recorder.SwitchTo(admin, "administrator");
        await recorder.SendAsync(HttpMethod.Delete, "/Branding/Splashscreen");
        await recorder.SendAsync(HttpMethod.Delete, "/Branding/Splashscreen");
        await recorder.SendAsync(HttpMethod.Get, "/Branding/Splashscreen");
        await recorder.SendAsync(HttpMethod.Get, "/System/Configuration/branding");

        recorder.Verify(Suite, "flow-splashscreen");
    }

    [Fact]
    public async Task NamedImages_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        await libraryManager.UpdatePeopleAsync(library.Movies[4], [new PersonInfo { Name = "Pia Painter", Type = PersonKind.Actor }], CancellationToken.None);

        var named = new List<(string Route, Guid Id)>
        {
            ("Genres/Drama", libraryManager.GetGenre("Drama").Id),
            ("MusicGenres/Rock", libraryManager.GetMusicGenre("Rock").Id),
            ("Studios/Studio One", libraryManager.GetStudio("Studio One").Id),
            ("Persons/Pia Painter", libraryManager.GetPerson("Pia Painter")!.Id),
            ("Artists/Zzyzx Acceptance Quartet", library.Artist.Id)
        };

        foreach (var (route, id) in named)
        {
            recorder.Note("-- " + route);
            await recorder.SendAsync(HttpMethod.Get, $"/{route}/Images/Primary");
            await recorder.SendAsync(HttpMethod.Post, $"/Items/{id}/Images/Primary", Png, PngType);
            await recorder.SendAsync(HttpMethod.Post, $"/Items/{id}/Images/Thumb", Png, PngType);
            await recorder.SendAsync(HttpMethod.Get, $"/{route}/Images/Primary");
            await recorder.SendAsync(HttpMethod.Get, $"/{route}/Images/Primary/0?maxWidth=1&format=Png");
            await recorder.SendAsync(HttpMethod.Get, $"/{route}/Images/Thumb/0");
            await recorder.SendAsync(HttpMethod.Head, $"/{route}/Images/Primary");
            await recorder.SendAsync(HttpMethod.Head, $"/{route}/Images/Primary/0");
            await recorder.SendAsync(HttpMethod.Get, $"/{route}/Images/Backdrop");
            await recorder.SendAsync(HttpMethod.Head, $"/{route}/Images/Backdrop/0");
        }

        recorder.Note("-- names that are not there");
        await recorder.SendAsync(HttpMethod.Get, "/Genres/Nosuch/Images/Primary");
        await recorder.SendAsync(HttpMethod.Get, "/MusicGenres/Nosuch/Images/Primary/0");
        await recorder.SendAsync(HttpMethod.Get, "/Studios/Nosuch/Images/Primary");
        await recorder.SendAsync(HttpMethod.Get, "/Persons/Nosuch/Images/Primary/0");
        await recorder.SendAsync(HttpMethod.Head, "/Artists/Nosuch/Images/Primary/0");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{library.Movies[4].Id}?userId={library.UserId}&fields=People");
        await recorder.SendAsync(HttpMethod.Get, "/Genres/Drama");

        recorder.Verify(Suite, "flow-named-images");
    }

    [Fact]
    public async Task ImageOptions_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var movie = library.Movies[3].Id;
        var images = $"/Items/{movie}/Images";

        await recorder.SendAsync(HttpMethod.Post, $"{images}/Primary", Png, PngType);
        await recorder.SendAsync(HttpMethod.Post, $"{images}/Backdrop", Png, PngType);
        await recorder.SendAsync(HttpMethod.Post, $"{images}/Thumb", Png, "image/x-png");
        await recorder.SendAsync(HttpMethod.Post, $"{images}/Banner", Png, "image/jpeg");
        await recorder.SendAsync(HttpMethod.Post, $"{images}/Art", "not an image", "text/plain");
        await recorder.SendAsync(HttpMethod.Post, $"{images}/Primary/0", Png, PngType);
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{Guid.Empty}/Images/Primary", Png, PngType);
        var info = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Get, images))!.AsArray();
        var tag = info[0]!["ImageTag"]!.GetValue<string>();

        foreach (var query in new[]
        {
            "fillWidth=10&fillHeight=10",
            "width=2&height=2",
            "maxWidth=1&maxHeight=1&quality=10",
            "blur=5",
            "backgroundColor=ff0000",
            "foregroundLayer=00ff00",
            "percentPlayed=50&unplayedCount=3",
            "addPlayedIndicator=true",
            "cropWhitespace=true",
            "format=Jpg",
            "format=Webp",
            "format=Gif",
            "format=Svg",
            "tag=" + tag,
            "tag=stale",
            "imageIndex=0",
            "format=Bmp&maxWidth=0"
        })
        {
            await recorder.SendAsync(HttpMethod.Get, $"{images}/Primary?{query}");
        }

        await recorder.SendAsync(HttpMethod.Get, $"{images}/Primary/0/{tag}/Png/1/1/50/2");
        await recorder.SendAsync(HttpMethod.Head, $"{images}/Primary/0/{tag}/Png/1/1/50/2");
        await recorder.SendAsync(HttpMethod.Get, $"{images}/Backdrop/0/{tag}/Jpg/10/10/0/0");
        await recorder.SendAsync(HttpMethod.Get, $"{images}/Backdrop/5/{tag}/Png/1/1/0/0");
        await recorder.SendAsync(HttpMethod.Head, $"{images}/Primary");
        await recorder.SendAsync(HttpMethod.Head, $"{images}/Primary/0");
        await recorder.SendAsync(HttpMethod.Head, $"{images}/Banner");
        await recorder.SendAsync(HttpMethod.Head, $"/Items/{Guid.Empty}/Images/Primary/0");
        await recorder.SendAsync(HttpMethod.Get, $"{images}/Backdrop/1");
        await recorder.SendAsync(HttpMethod.Delete, $"{images}/Backdrop/3");
        await recorder.SendAsync(HttpMethod.Delete, $"/Items/{Guid.Empty}/Images/Primary");
        await recorder.SendAsync(HttpMethod.Get, images);
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}?userId={library.UserId}&fields=PrimaryImageAspectRatio&enableImageTypes=Primary,Backdrop,Thumb,Banner");

        recorder.Verify(Suite, "flow-image-options");
    }
}
