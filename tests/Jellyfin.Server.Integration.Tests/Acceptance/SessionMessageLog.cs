using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Extensions.Json;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// A client connection of a session that writes down the messages of chosen types the server
/// sends it (by default the SyncPlay ones), in place of the web socket a real client would hold.
/// </summary>
/// <remarks>
/// The server sends a message synchronously up to this controller, before it answers the request
/// that caused it, so the messages of a request are all here when its response is. Positions are
/// rounded down to whole seconds: while a group plays, the server adds the milliseconds that have
/// passed since the last change. A shuffled playlist is sorted by item id, as its order is random.
/// </remarks>
internal sealed class SessionMessageLog : ISessionController
{
    private const long TicksPerSecond = 10_000_000;

    private readonly Lock _lock = new();
    private readonly List<string> _pending = [];
    private readonly SessionMessageType[] _types;
    private JsonObject? _playQueue;

    public SessionMessageLog(string name, params SessionMessageType[] types)
    {
        Name = name;
        _types = types.Length > 0 ? types : [SessionMessageType.SyncPlayCommand, SessionMessageType.SyncPlayGroupUpdate];
    }

    /// <summary>
    /// Gets the name of the session's user, for the recording.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets or sets a value indicating whether the item ids of the messages are in a random order,
    /// as after a shuffle or an instant mix; they are then sorted.
    /// </summary>
    public bool Unordered { get; set; }

    /// <inheritdoc />
    public bool IsSessionActive => true;

    /// <inheritdoc />
    public bool SupportsMediaControl => false;

    /// <summary>
    /// Gets the playlist item ids of the last play queue the session received.
    /// </summary>
    public IReadOnlyList<Guid> Playlist
    {
        get
        {
            lock (_lock)
            {
                return _playQueue?[nameof(Playlist)]?.AsArray().Select(i => Guid.Parse(i!["PlaylistItemId"]!.GetValue<string>())).ToList() ?? [];
            }
        }
    }

    /// <summary>
    /// Gets the playlist item id of the item playing in the last play queue the session received.
    /// </summary>
    public Guid Playing
    {
        get
        {
            lock (_lock)
            {
                var index = _playQueue?["PlayingItemIndex"]?.GetValue<int>() ?? -1;
                return index < 0 ? Guid.Empty : Playlist[index];
            }
        }
    }

    /// <inheritdoc />
    public Task SendMessage<T>(SessionMessageType name, Guid messageId, T data, CancellationToken cancellationToken)
    {
        if (_types.Contains(name))
        {
            var node = JsonSerializer.SerializeToNode(data, data!.GetType(), JsonDefaults.Options)!.AsObject();
            lock (_lock)
            {
                if (node["Type"]?.GetValue<string>() == "PlayQueue")
                {
                    _playQueue = node["Data"]!.DeepClone().AsObject();
                }

                Normalize(node);
                if (Unordered && node["ItemIds"] is JsonArray ids)
                {
                    node["ItemIds"] = new JsonArray([.. ids.Select(i => i!.GetValue<string>()).Order(StringComparer.Ordinal).Select(i => JsonValue.Create(i))]);
                }

                _pending.Add(name + " " + node.ToJsonString());
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Takes the messages received since the last call.
    /// </summary>
    /// <returns>The messages, oldest first, each as its type and its JSON.</returns>
    public IReadOnlyList<string> Drain()
    {
        lock (_lock)
        {
            var messages = _pending.ToList();
            _pending.Clear();
            return messages;
        }
    }

    private static void Normalize(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in new[] { "PositionTicks", "StartPositionTicks" }.Where(o.ContainsKey))
                {
                    var ticks = o[key]!.GetValue<long>();
                    o[key] = ticks - (ticks % TicksPerSecond);
                }

                if (o["ShuffleMode"]?.GetValue<string>() == "Shuffle" && o[nameof(Playlist)] is JsonArray playlist)
                {
                    o[nameof(Playlist)] = new JsonArray([.. playlist.OrderBy(i => i!["ItemId"]!.GetValue<string>(), StringComparer.Ordinal).Select(i => i!.DeepClone())]);
                }

                foreach (var child in o.Select(p => p.Value).ToList())
                {
                    Normalize(child);
                }

                break;
            case JsonArray a:
                foreach (var child in a)
                {
                    Normalize(child);
                }

                break;
        }
    }
}
