using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.LiveTv.Guide;
using MediaBrowser.Common;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Streams opened from a legacy HDHomeRun tuner, whose lineup names its channels with
/// hdhomerun:// addresses: the server then locks a tuner over the device's control protocol
/// (TCP port 65001), tunes it, and has it send the stream as RTP over UDP. The device is a fake
/// in this test: its discover.json and lineup.json come from a small HTTP server on the loopback
/// address, and its control port answers get and set messages. Cases: the first tuner busy, so the
/// second is taken, the stream read and closed; every tuner busy; and a channel the device answers
/// with a corrupt message, after which the server releases its lock and goes on. Recorded: the
/// control messages the device received (lock keys and the UDP port masked), the open and close
/// answers, and the start of the stream.
/// </summary>
/// <remarks>
/// The control port is fixed by the protocol, so the test needs port 65001 on the loopback
/// address free.
/// </remarks>
public sealed partial class HdHomerunLegacyAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "HdHomerunLegacy";

    private readonly AcceptanceApplicationFactory _factory;

    public HdHomerunLegacyAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HdHomerunLegacy_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();

        using var device = new FakeDevice();
        device.Start();
        var baseUrl = $"http://127.0.0.1:{device.HttpPort}";
        device.Files["/discover.json"] = $$"""{"FriendlyName":"HDHomeRun DUAL","ModelNumber":"HDHR3-US","DeviceID":"1A2B3C4D","BaseURL":"{{baseUrl}}","LineupURL":"{{baseUrl}}/lineup.json","TunerCount":2}""";
        device.Files["/lineup.json"] = """
            [
              {"GuideNumber":"5.1","GuideName":"Legacy One","URL":"hdhomerun://1A2B3C4D-0/ch183-3"},
              {"GuideNumber":"7.1","GuideName":"Legacy Odd","URL":"hdhomerun://1A2B3C4D-0/ch999"}
            ]
            """;

        var json = new JsonObject { ["Type"] = "hdhomerun", ["Url"] = baseUrl, ["FriendlyName"] = "Legacy tuner", ["ImportFavoritesOnly"] = false, ["AllowHWTranscoding"] = false, ["TunerCount"] = 0 };
        using (var response = await client.PostAsync(new Uri("/LiveTv/TunerHosts", UriKind.Relative), new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
            var tuner = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!;
            recorder.Note($"add tuner: {(int)response.StatusCode}, device id {tuner["DeviceId"]?.ToString() ?? "-"}");
        }

        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();
        var channels = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Channels?userId={user}&sortBy=SortName", token))!["Items"]!.AsArray();
        recorder.Note("channels: " + string.Join(", ", channels.Select(c => $"{c!["Number"]} {c["Name"]}").Order(StringComparer.Ordinal)));
        string Channel(string number) => channels.First(c => c!["Number"]!.GetValue<string>() == number)!["Id"]!.GetValue<string>();
        recorder.Note("device files fetched: " + string.Join(", ", device.Fetched.Distinct().Order(StringComparer.Ordinal)));

        void Messages(string title)
        {
            var lines = new List<string>();
            while (device.Log.TryDequeue(out var line))
            {
                lines.Add(line);
            }

            recorder.Note($"{title}: {(lines.Count == 0 ? "none" : string.Join("; ", lines))}");
        }

        async Task<JsonNode?> OpenAsync(string title, string channel)
        {
            using var info = await client.PostAsync(new Uri($"/Items/{channel}/PlaybackInfo?userId={user}", UriKind.Relative), new StringContent("{}", Encoding.UTF8, "application/json"), token);
            var source = JsonNode.Parse(await info.Content.ReadAsStringAsync(token))!["MediaSources"]!.AsArray().First()!;
            recorder.Note($"{title}, source: protocol {source["Protocol"]}, requires opening {source["RequiresOpening"]}, id {source["Id"]!.GetValue<string>().Split('_')[0]}_...");
            var openToken = Uri.EscapeDataString(source["OpenToken"]!.GetValue<string>());
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            using var response = await client.PostAsync(new Uri($"/LiveStreams/Open?openToken={openToken}&userId={user}&itemId={channel}", UriKind.Relative), new StringContent("{}", Encoding.UTF8, "application/json"), timeout.Token);
            var body = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode)
            {
                recorder.Note($"{title}, open: {(int)response.StatusCode}");
                return null;
            }

            var opened = JsonNode.Parse(body)!["MediaSource"]!;
            var path = new Uri(opened["Path"]!.GetValue<string>()).AbsolutePath;
            recorder.Note($"{title}, open: {(int)response.StatusCode}, protocol {opened["Protocol"]}, path {Guid32().Replace(path, "<id>")}");
            return opened;
        }

        async Task ReadAndCloseAsync(string title, JsonNode opened)
        {
            var path = new Uri(opened["Path"]!.GetValue<string>()).PathAndQuery;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var text = new StringBuilder();
            try
            {
                using var response = await client.GetAsync(new Uri(path, UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                recorder.Note($"{title}, stream: {(int)response.StatusCode}, {response.Content.Headers.ContentType}");
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                var buffer = new byte[256];
                while (text.ToString().Split('\n').Length <= 3)
                {
                    var read = await stream.ReadAsync(buffer, timeout.Token);
                    if (read == 0)
                    {
                        break;
                    }

                    text.Append(Encoding.ASCII.GetString(buffer, 0, read));
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                recorder.Note($"{title}, stream: timed out");
            }

            recorder.Note($"{title}, stream starts: {string.Join(" | ", text.ToString().Split('\n').Take(3))}");

            using (var response = await client.PostAsync(new Uri($"/LiveStreams/Close?liveStreamId={Uri.EscapeDataString(opened["LiveStreamId"]!.GetValue<string>())}", UriKind.Relative), null, token))
            {
                recorder.Note($"{title}, close: {(int)response.StatusCode}");
            }

            // The lock is released when the stream's reader stops, after the close has answered.
            for (var attempt = 0; attempt < 100 && !device.Streaming.IsEmpty; attempt++)
            {
                await Task.Delay(100, token);
            }
        }

        Messages("before opening");

        device.Busy[0] = true;
        var one = await OpenAsync("Legacy One with tuner 0 busy", Channel("5.1"));
        Messages("messages to open it");
        if (one is not null)
        {
            await ReadAndCloseAsync("Legacy One", one);
        }

        Messages("messages to close it");

        device.Busy[1] = true;
        await OpenAsync("Legacy One with every tuner busy", Channel("5.1"));
        Messages("messages");

        device.Busy.Clear();
        var odd = await OpenAsync("Legacy Odd, answered with a corrupt message", Channel("7.1"));
        Messages("messages to open it");
        if (odd is not null)
        {
            await ReadAndCloseAsync("Legacy Odd", odd);
        }

        Messages("messages to close it");

        recorder.Verify(Suite, "flow-hdhomerun-legacy");
    }

    [GeneratedRegex("[0-9a-f]{32}")]
    private static partial Regex Guid32();

    /// <summary>
    /// The legacy device: an HTTP server for its two files, and its control port, which answers
    /// get and set messages and, once a tuner's target is set, sends RTP packets to it.
    /// </summary>
    private sealed class FakeDevice : IDisposable
    {
        private const ushort GetSetRequest = 4;
        private const ushort GetSetReply = 5;

        private readonly CancellationTokenSource _stop = new();
        private readonly TcpListener _http = new(IPAddress.Loopback, 0);
        private readonly TcpListener _control = new(IPAddress.Loopback, 65001);
        private readonly ConcurrentDictionary<string, string> _keys = new();

        public ConcurrentDictionary<string, string> Files { get; } = new();

        public ConcurrentQueue<string> Fetched { get; } = new();

        public ConcurrentQueue<string> Log { get; } = new();

        public ConcurrentDictionary<int, bool> Busy { get; } = new();

        public ConcurrentDictionary<int, CancellationTokenSource> Streaming { get; } = new();

        public int HttpPort => ((IPEndPoint)_http.LocalEndpoint).Port;

        public void Start()
        {
            _http.Start();
            _control.Start();
            _ = AcceptAsync(_http, ServeHttpAsync);
            _ = AcceptAsync(_control, ServeControlAsync);
        }

        public void Dispose()
        {
            _stop.Cancel();
            foreach (var sender in Streaming.Values)
            {
                sender.Cancel();
            }

            _http.Dispose();
            _control.Dispose();
            _stop.Dispose();
        }

        private static byte[] Reply(string name, string value, bool corrupt)
        {
            var payload = new List<byte> { 3 };
            payload.Add((byte)(Encoding.UTF8.GetByteCount(name) + 1));
            payload.AddRange(Encoding.UTF8.GetBytes(name));
            payload.Add(0);
            payload.Add(4);
            payload.Add((byte)(Encoding.UTF8.GetByteCount(value) + 1));
            payload.AddRange(Encoding.UTF8.GetBytes(value));
            payload.Add(0);
            var packet = new byte[4 + payload.Count + 4];
            BinaryPrimitives.WriteUInt16BigEndian(packet, GetSetReply);
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), (ushort)payload.Count);
            payload.CopyTo(packet, 4);
            var crc = Crc32.Compute(packet.AsSpan(0, 4 + payload.Count));
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4 + payload.Count), corrupt ? crc ^ 0xFFFF : crc);
            return packet;
        }

        private async Task AcceptAsync(TcpListener listener, Func<TcpClient, Task> serve)
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient connection;
                try
                {
                    connection = await listener.AcceptTcpClientAsync(_stop.Token);
                }
                catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    return;
                }

                _ = Task.Run(async () =>
                {
                    using (connection)
                    {
                        try
                        {
                            await serve(connection);
                        }
                        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or EndOfStreamException)
                        {
                        }
                    }
                });
            }
        }

        private async Task ServeHttpAsync(TcpClient connection)
        {
            var stream = connection.GetStream();
            var request = new StringBuilder();
            var buffer = new byte[1024];
            while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buffer, _stop.Token);
                if (read == 0)
                {
                    return;
                }

                request.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }

            var path = request.ToString().Split(' ')[1];
            Fetched.Enqueue(path);
            var found = Files.TryGetValue(path, out var body);
            var bytes = Encoding.UTF8.GetBytes(body ?? "not found");
            var head = $"HTTP/1.1 {(found ? "200 OK" : "404 Not Found")}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), _stop.Token);
            await stream.WriteAsync(bytes, _stop.Token);
        }

        private async Task ServeControlAsync(TcpClient connection)
        {
            var stream = connection.GetStream();
            var header = new byte[4];
            while (true)
            {
                await stream.ReadExactlyAsync(header, _stop.Token);
                var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
                var body = new byte[length + 4];
                await stream.ReadExactlyAsync(body, _stop.Token);
                if (BinaryPrimitives.ReadUInt16BigEndian(header) != GetSetRequest)
                {
                    Log.Enqueue("unknown message");
                    continue;
                }

                string? name = null;
                string? value = null;
                var keyed = false;
                for (var offset = 0; offset < length;)
                {
                    var tag = body[offset++];
                    var size = body[offset++];
                    var data = body.AsSpan(offset, size);
                    offset += size;
                    switch (tag)
                    {
                        case 3:
                            name = Encoding.UTF8.GetString(data[..^1]);
                            break;
                        case 4:
                            value = Encoding.UTF8.GetString(data[..^1]);
                            break;
                        case 21:
                            keyed = true;
                            break;
                    }
                }

                await stream.WriteAsync(Answer(name ?? string.Empty, value, keyed), _stop.Token);
            }
        }

        private byte[] Answer(string name, string? value, bool keyed)
        {
            var parts = name.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var tuner = int.Parse(parts[0]["tuner".Length..], CultureInfo.InvariantCulture);
            var setting = parts[1];
            var shown = value;
            if (setting == "lockkey" && value is not null && value != "none")
            {
                shown = "<key>";
            }
            else if (setting == "target" && value is not null && value.StartsWith("rtp://", StringComparison.Ordinal))
            {
                shown = value[..value.LastIndexOf(':')] + ":<port>";
            }

            Log.Enqueue($"{(value is null ? "get" : "set")} tuner{tuner} {setting}{(shown is null ? string.Empty : " " + shown)}{(keyed ? " (keyed)" : string.Empty)}");

            if (value is null)
            {
                return Reply(name, setting == "lockkey" ? (Busy.TryGetValue(tuner, out var busy) && busy ? "40404" : _keys.GetValueOrDefault(name, "none")) : string.Empty, false);
            }

            switch (setting)
            {
                case "lockkey":
                    _keys[name] = value;
                    if (value == "none")
                    {
                        _keys.TryRemove(name, out _);
                    }

                    break;
                case "channel" when value == "999":
                    return Reply(name, value, true);
                case "target" when value == "none":
                    if (Streaming.TryRemove(tuner, out var sender))
                    {
                        sender.Cancel();
                    }

                    break;
                case "target":
                    var uri = new Uri(value.Replace("rtp://", "udp://", StringComparison.Ordinal));
                    var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    Streaming[tuner] = stop;
                    _ = SendAsync(new IPEndPoint(IPAddress.Parse(uri.Host), uri.Port), stop.Token);
                    break;
            }

            return Reply(name, value, false);
        }

        private static async Task SendAsync(IPEndPoint target, CancellationToken cancellationToken)
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            try
            {
                for (var packet = 0; packet < 1500 && !cancellationToken.IsCancellationRequested; packet++)
                {
                    var payload = Encoding.ASCII.GetBytes($"packet {packet}\n");
                    var datagram = new byte[12 + payload.Length];
                    datagram[0] = 0x80;
                    datagram[1] = 33;
                    BinaryPrimitives.WriteUInt16BigEndian(datagram.AsSpan(2), (ushort)packet);
                    payload.CopyTo(datagram, 12);
                    await udp.SendAsync(datagram, target, cancellationToken);
                    await Task.Delay(20, cancellationToken);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException)
            {
            }
        }
    }
}
