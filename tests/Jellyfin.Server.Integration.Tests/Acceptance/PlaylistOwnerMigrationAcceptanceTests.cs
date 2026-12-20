using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Server.Migrations.Routines;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that gives playlists without an owner one, run on playlists left as older
/// servers left them (all made as not public): one shared with a user who may only view it and
/// two who may edit it, one
/// shared with nobody, and one with an owner; then, run again, one shared only with a user who
/// may view it. Recorded: each playlist's owner, shares and access, as the server keeps and
/// serves them, and what the migration reports.
/// </summary>
/// <remarks>
/// The routine is internal to the server, so it is found by name and run, as in
/// <see cref="MergeDuplicatePeopleAcceptanceTests"/>, in a scope of the server's container; the
/// owners are taken away through the library manager.
/// </remarks>
public sealed class PlaylistOwnerMigrationAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "PlaylistOwnerMigration";

    private readonly AcceptanceApplicationFactory _factory;

    public PlaylistOwnerMigrationAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PlaylistOwnerMigration_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var admin = Guid.Parse(JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>());
        var labels = new Dictionary<Guid, string> { [admin] = "the administrator", [Guid.Empty] = "nobody" };

        async Task<Guid> UserAsync(string name)
        {
            using var content = new StringContent(JsonSerializer.Serialize(new { Name = name, Password = name.ToLowerInvariant() + "-secret" }), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(new Uri("/Users/New", UriKind.Relative), content, token);
            var id = Guid.Parse(JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>());
            labels[id] = name;
            return id;
        }

        var viewer = await UserAsync("Viewer");
        var editor = await UserAsync("Editor");
        var second = await UserAsync("Second Editor");

        var library = _factory.Services.GetRequiredService<ILibraryManager>();
        var playlists = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var name in new[] { "Shared", "Shared With Nobody", "Owned", "Shared To View" })
        {
            using var content = new StringContent(JsonSerializer.Serialize(new { Name = name, UserId = admin, MediaType = "Video", IsPublic = false }), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(new Uri("/Playlists", UriKind.Relative), content, token);
            playlists[name] = Guid.Parse(JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>());
            recorder.Note($"{name}: made: {(int)response.StatusCode}");
        }

        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        async Task LoseOwnerAsync(string name, params PlaylistUserPermissions[] shares)
        {
            var playlist = (Playlist)library.GetItemById(playlists[name])!;
            playlist.OwnerUserId = Guid.Empty;
            playlist.Shares = shares;
            await playlist.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None);
        }

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            foreach (var (name, id) in playlists)
            {
                var playlist = (Playlist)library.GetItemById(id)!;
                var kept = $"owner {labels[playlist.OwnerUserId]}, open access {playlist.OpenAccess}, shares [{string.Join(", ", playlist.Shares.Select(s => $"{labels[s.UserId]}{(s.CanEdit ? " (edit)" : string.Empty)}"))}]";
                using var response = await client.GetAsync(new Uri($"/Playlists/{id:N}", UriKind.Relative), token);
                if (!response.IsSuccessStatusCode)
                {
                    recorder.Note($"{name}: kept: {kept}; served to the administrator: {(int)response.StatusCode}");
                    continue;
                }

                var served = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!;
                var servedShares = (served["Shares"] as JsonArray ?? []).Select(s => $"{labels[Guid.Parse(s!["UserId"]!.GetValue<string>())]}{(s!["CanEdit"]!.GetValue<bool>() ? " (edit)" : string.Empty)}");
                recorder.Note($"{name}: kept: {kept}; served to the administrator: open access {served["OpenAccess"]}, shares [{string.Join(", ", servedShares)}]");
            }
        }

        await NoteAsync("as made");

        await LoseOwnerAsync("Shared", new PlaylistUserPermissions(viewer, false), new PlaylistUserPermissions(editor, true), new PlaylistUserPermissions(second, true));
        await LoseOwnerAsync("Shared With Nobody");
        await NoteAsync("as older servers left them");

        var type = typeof(MergeDuplicatePeople).Assembly.GetType("Jellyfin.Server.Migrations.Routines.FixPlaylistOwner", true)!;
        string Migrate()
        {
            using var scope = _factory.Services.CreateScope();
            var routine = ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
            try
            {
                type.GetMethod("Perform")!.Invoke(routine, null);
                return "completed";
            }
            catch (TargetInvocationException ex)
            {
                return $"failed with {ex.InnerException!.GetType().Name}";
            }
        }

        recorder.Note("migration: " + Migrate());
        await NoteAsync("after the migration");

        await LoseOwnerAsync("Shared To View", new PlaylistUserPermissions(viewer, false));
        recorder.Note("migration with a playlist shared only to view: " + Migrate());
        await NoteAsync("after the migration is run again");

        recorder.Verify(Suite, "flow-playlist-owner-migration");
    }
}
