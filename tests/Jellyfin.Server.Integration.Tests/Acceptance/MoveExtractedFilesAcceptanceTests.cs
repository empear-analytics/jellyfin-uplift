using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Migrations.Routines;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that moves subtitles and attachments extracted by older servers from their old
/// places, named by a hash of the media file, to the folders of each item: two movies, one with
/// embedded subtitles in ASS, PGS and SubRip form, one without a codec and one whose old file is
/// missing, and attachments found in the old data folder, in the old cache folder by name and by
/// index, one without a name and one cover image; one subtitle and one attachment already have a
/// file at the new place. Left-over one-letter folders and the old attachment cache are there
/// too. The migration is run twice. Recorded: where each file is after each run.
/// </summary>
/// <remarks>
/// As in <see cref="MergeDuplicatePeopleAcceptanceTests"/>, the routine is run in a scope of the
/// server's container. The streams and attachments are written into the server's database; the
/// old file names are made the way the old servers made them.
/// </remarks>
public sealed class MoveExtractedFilesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "MoveExtractedFiles";

    private readonly AcceptanceApplicationFactory _factory;

    public MoveExtractedFilesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MoveExtractedFiles_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "move-extracted-files-" + Path.GetFileName(_factory.Root));
        var appPaths = _factory.Services.GetRequiredService<IApplicationPaths>();
        var pathManager = _factory.Services.GetRequiredService<IPathManager>();
        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();

        OfflineLibraries.DisableRemoteFetchers(_factory);
        OfflineLibraries.Write(root, "Subbed (2020)/Subbed (2020).mkv");
        OfflineLibraries.Write(root, "Plain (2020)/Plain (2020).mkv");
        await OfflineLibraries.AddAsync(_factory, client, "Extracted", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .ToDictionary(i => Path.GetFileNameWithoutExtension(i["Path"]!.GetValue<string>()).Replace(" (2020)", string.Empty, StringComparison.Ordinal), i => (Id: Guid.Parse(i["Id"]!.GetValue<string>()), Path: i["Path"]!.GetValue<string>()));
        var subbed = movies["Subbed"];
        var plain = movies["Plain"];

        // The old names, made as the old servers made them.
        string OldSubtitle((Guid Id, string Path) movie, int index, string extension)
        {
            var ticks = File.GetLastWriteTimeUtc(movie.Path).Ticks.ToString(CultureInfo.InvariantCulture);
            // The old servers named the file by this hash; it is a name, not a protection.
#pragma warning disable CA5351
            var name = new Guid(MD5.HashData(Encoding.Unicode.GetBytes(movie.Path + "_" + index.ToString(CultureInfo.InvariantCulture) + "_" + ticks))) + extension;
#pragma warning restore CA5351
            return Path.Join(appPaths.DataPath, "subtitles", name[..1], name);
        }

        string OldAttachmentData((Guid Id, string Path) movie, int index)
        {
            var ticks = File.GetLastWriteTimeUtc(movie.Path).Ticks.ToString(CultureInfo.InvariantCulture);
            var name = (movie.Path + index.ToString(CultureInfo.InvariantCulture) + "_" + ticks).GetMD5().ToString("D", CultureInfo.InvariantCulture);
            return Path.Join(appPaths.DataPath, "attachments", name[..1], name);
        }

        string OldAttachmentCache((Guid Id, string Path) movie, string name)
            => Path.Join(appPaths.CachePath, "attachments", movie.Id.ToString("N", CultureInfo.InvariantCulture), name);

        string NewSubtitle((Guid Id, string Path) movie, int index, string extension)
            => pathManager.GetSubtitlePath(movie.Id.ToString("N", CultureInfo.InvariantCulture), index, extension)!;

        string NewAttachment((Guid Id, string Path) movie, string name)
            => pathManager.GetAttachmentPath(movie.Id.ToString("N", CultureInfo.InvariantCulture), name)!;

        var files = new List<(string Label, string Path)>
        {
            ("old ASS subtitle", OldSubtitle(subbed, 2, ".ass")),
            ("new ASS subtitle", NewSubtitle(subbed, 2, ".ass")),
            ("old PGS subtitle", OldSubtitle(subbed, 3, ".sup")),
            ("new PGS subtitle", NewSubtitle(subbed, 3, ".sup")),
            ("old SubRip subtitle", OldSubtitle(subbed, 4, ".srt")),
            ("new SubRip subtitle", NewSubtitle(subbed, 4, ".srt")),
            ("old subtitle without a codec", OldSubtitle(subbed, 5, ".srt")),
            ("new subtitle without a codec", NewSubtitle(subbed, 5, ".srt")),
            ("new subtitle whose old file is missing", NewSubtitle(subbed, 6, ".srt")),
            ("old font in the data folder", OldAttachmentData(subbed, 0)),
            ("new font", NewAttachment(subbed, "font.ttf")),
            ("old cover image", OldAttachmentData(subbed, 1)),
            ("new cover image", NewAttachment(subbed, "cover.jpg")),
            ("old font in the cache by name", OldAttachmentCache(subbed, "other.otf")),
            ("new font from the cache by name", NewAttachment(subbed, "other.otf")),
            ("old nameless attachment in the data folder", OldAttachmentData(subbed, 3)),
            ("new nameless attachment", NewAttachment(subbed, "3")),
            ("old font in the cache by index", OldAttachmentCache(plain, "0")),
            ("new font from the cache by index", NewAttachment(plain, "dir/inner.ttf")),
            ("old second font in the cache by index", OldAttachmentCache(plain, "1")),
            ("new second font", NewAttachment(plain, "second.ttf")),
            ("left-over one-letter subtitle folder", Path.Join(appPaths.DataPath, "subtitles", "z", "left.srt")),
            ("two-letter subtitle folder", Path.Join(appPaths.DataPath, "subtitles", "zz", "kept.srt")),
            ("left-over one-letter attachment folder", Path.Join(appPaths.DataPath, "attachments", "z", "left.bin")),
        };

        void Make(string label, string? content = null)
        {
            var path = files.First(f => f.Label == label).Path;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content ?? label);
        }

        foreach (var label in files.Select(f => f.Label).Where(l => !l.StartsWith("new ", StringComparison.Ordinal)))
        {
            Make(label);
        }

        Make("new PGS subtitle", "already there");
        Make("new second font", "already there");

        var context0 = await dbFactory.CreateDbContextAsync(token);
        await using (context0)
        {
            var subbedEntity = await context0.BaseItems.SingleAsync(b => b.Id.Equals(subbed.Id), token);
            var plainEntity = await context0.BaseItems.SingleAsync(b => b.Id.Equals(plain.Id), token);
            foreach (var (index, codec) in new (int, string?)[] { (2, "ass"), (3, "PGSSUB"), (4, "subrip"), (5, null), (6, "srt") })
            {
                context0.MediaStreamInfos.Add(new MediaStreamInfo { ItemId = subbed.Id, Item = subbedEntity, StreamIndex = index, StreamType = MediaStreamTypeEntity.Subtitle, Codec = codec });
            }

            context0.MediaStreamInfos.Add(new MediaStreamInfo { ItemId = subbed.Id, Item = subbedEntity, StreamIndex = 7, StreamType = MediaStreamTypeEntity.Subtitle, Codec = "srt", IsExternal = true });
            context0.AttachmentStreamInfos.Add(new AttachmentStreamInfo { ItemId = subbed.Id, Item = subbedEntity, Index = 0, Codec = "ttf", Filename = "font.ttf" });
            context0.AttachmentStreamInfos.Add(new AttachmentStreamInfo { ItemId = subbed.Id, Item = subbedEntity, Index = 1, Codec = "mjpeg", Filename = "cover.jpg" });
            context0.AttachmentStreamInfos.Add(new AttachmentStreamInfo { ItemId = subbed.Id, Item = subbedEntity, Index = 2, Codec = "otf", Filename = "other.otf" });
            context0.AttachmentStreamInfos.Add(new AttachmentStreamInfo { ItemId = subbed.Id, Item = subbedEntity, Index = 3, Codec = "bin" });
            context0.AttachmentStreamInfos.Add(new AttachmentStreamInfo { ItemId = subbed.Id, Item = subbedEntity, Index = 4, Codec = "ttf", Filename = "missing.ttf" });
            context0.AttachmentStreamInfos.Add(new AttachmentStreamInfo { ItemId = plain.Id, Item = plainEntity, Index = 0, Codec = "ttf", Filename = "dir/inner.ttf" });
            context0.AttachmentStreamInfos.Add(new AttachmentStreamInfo { ItemId = plain.Id, Item = plainEntity, Index = 1, Codec = "ttf", Filename = "second.ttf" });
            await context0.SaveChangesAsync(token);
        }

        void Note(string title)
        {
            recorder.Note("-- " + title);
            foreach (var (label, path) in files)
            {
                recorder.Note($"{label}: {(File.Exists(path) ? File.ReadAllText(path) : "none")}");
            }

            recorder.Note($"old attachment cache: {(Directory.Exists(Path.Join(appPaths.CachePath, "attachments")) ? "there" : "gone")}");
        }

        async Task MigrateAsync()
        {
            var scope = _factory.Services.CreateAsyncScope();
            await using (scope)
            {
                await ActivatorUtilities.CreateInstance<MoveExtractedFiles>(scope.ServiceProvider).PerformAsync(token);
            }
        }

        Note("as older servers left them");
        await MigrateAsync();
        Note("after the migration");
        await MigrateAsync();
        Note("after the migration is run again");

        recorder.Verify(Suite, "flow-move-extracted-files");
    }
}
