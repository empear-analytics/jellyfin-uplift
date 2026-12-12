using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the WebSocket: connecting with and without a token, keep-alives, the
/// periodic subscriptions to sessions, scheduled tasks and the activity log (start, the
/// messages they push, stop), and messages the server does not understand.
/// </summary>
/// <remarks>
/// The subscriptions push on timers, so the recording notes which message types arrive in each
/// step, not how many. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
public sealed class WebSocketAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "WebSocket";

    private readonly AcceptanceApplicationFactory _factory;

    public WebSocketAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task WebSocket_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var address = new UriBuilder(_factory.Server.BaseAddress) { Scheme = "ws", Path = "socket" }.Uri;

        // Without a token, and with a wrong one, the connection is refused.
        foreach (var (title, header) in new[] { ("no token", AuthHelper.DummyAuthHeader), ("a wrong token", AuthHelper.DummyAuthHeader + ", Token=wrong") })
        {
            var refused = _factory.Server.CreateWebSocketClient();
            refused.ConfigureRequest = request => request.Headers.Authorization = header;
            try
            {
                using var socket = await refused.ConnectAsync(address, token);
                recorder.Note($"connect with {title}: connected");
            }
            catch (InvalidOperationException ex)
            {
                recorder.Note($"connect with {title}: refused ({ex.Message.Split('.')[0]})");
            }
        }

        var webSocketClient = _factory.Server.CreateWebSocketClient();
        webSocketClient.ConfigureRequest = request => request.Headers.Authorization = AuthHelper.DummyAuthHeader + ", Token=" + _factory.AccessToken;
        using var webSocket = await webSocketClient.ConnectAsync(address, token);
        recorder.Note($"connect with the token: {webSocket.State}");

        var received = new ConcurrentQueue<JsonNode>();
        using var stop = new CancellationTokenSource();
        var reader = Task.Run(() => ReadAsync(webSocket, received, stop.Token), token);

        async Task SendAsync(string text)
        {
            if (webSocket.State != WebSocketState.Open)
            {
                recorder.Note($"not sent, the connection is {webSocket.State}: {text}");
                return;
            }

            await webSocket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, token);
        }

        async Task SendMessageAsync(string type, string? data = null)
            => await SendAsync(JsonSerializer.Serialize(new { MessageType = type, Data = data }));

        async Task<bool> WaitForAsync(string type, int seconds = 15)
        {
            for (var attempt = 0; attempt < seconds * 10; attempt++)
            {
                if (received.Any(m => m["MessageType"]?.GetValue<string>() == type))
                {
                    return true;
                }

                await Task.Delay(100, token);
            }

            return false;
        }

        void Note(string step)
        {
            // Only the types under test: other broadcasts (a library change, say) can come at any time.
            var types = received.Select(m => m["MessageType"]?.GetValue<string>() ?? "?").Where(t => t is "ForceKeepAlive" or "KeepAlive" or "Sessions" or "ScheduledTasksInfo" or "ActivityLogEntry").Distinct().Order(StringComparer.Ordinal);
            recorder.Note($"{step}: {string.Join(", ", types)} ({webSocket.State})");
            received.Clear();
        }

        await WaitForAsync("ForceKeepAlive", 5);
        Note("on connect");

        await SendMessageAsync("KeepAlive");
        await WaitForAsync("KeepAlive", 5);
        Note("after KeepAlive");

        // The subscriptions push when something happens: a new sign-in for sessions, a task
        // run for scheduled tasks.
        await SendMessageAsync("SessionsStart", "0,500");
        using (var other = _factory.CreateClient())
        {
            other.DefaultRequestHeaders.Add("Authorization", "MediaBrowser Client=\"Acceptance\", Device=\"Socket Watcher\", DeviceId=\"socket-watcher\", Version=\"1.0\"");
            var admin = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Name"]!.GetValue<string>();
            using (await other.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), new StringContent(JsonSerializer.Serialize(new { Username = admin, Pw = string.Empty }), Encoding.UTF8, "application/json"), token))
            {
            }
        }

        recorder.Note("sessions pushed: " + await WaitForAsync("Sessions"));
        var sessions = received.FirstOrDefault(m => m["MessageType"]?.GetValue<string>() == "Sessions")?["Data"] as JsonArray ?? [];
        recorder.Note("a pushed session has: " + string.Join(", ", (sessions.OfType<JsonObject>().FirstOrDefault() ?? []).Select(p => p.Key).Where(k => k is "Id" or "UserId" or "Client" or "DeviceName" or "SupportsRemoteControl" or "PlayState").Order(StringComparer.Ordinal)));
        Note("after SessionsStart");

        await SendMessageAsync("ScheduledTasksInfoStart", "0,500");
        var clean = JsonNode.Parse(await client.GetStringAsync("/ScheduledTasks", token))!.AsArray().First(t => t!["Key"]!.GetValue<string>() == "CleanActivityLog")!["Id"]!.GetValue<string>();
        using (await client.PostAsync(new Uri($"/ScheduledTasks/Running/{clean}", UriKind.Relative), null, token))
        {
        }

        recorder.Note("scheduled tasks pushed: " + await WaitForAsync("ScheduledTasksInfo"));
        var tasks = received.FirstOrDefault(m => m["MessageType"]?.GetValue<string>() == "ScheduledTasksInfo")?["Data"] as JsonArray ?? [];
        recorder.Note($"pushed tasks: {tasks.Count}");

        // The task pushes again when it ends: wait for that, so it does not land in a later step.
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var state = JsonNode.Parse(await client.GetStringAsync($"/ScheduledTasks/{clean}", token))!["State"]!.GetValue<string>();
            if (state == "Idle")
            {
                break;
            }

            await Task.Delay(100, token);
        }

        await Task.Delay(1000, token);
        Note("after ScheduledTasksInfoStart");

        await SendMessageAsync("ActivityLogEntryStart", "0,500");
        using (await client.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent("{\"Name\":\"Socket User\"}", Encoding.UTF8, "application/json"), token))
        {
        }

        recorder.Note("activity log pushed: " + await WaitForAsync("ActivityLogEntry"));
        Note("while subscribed");

        await SendMessageAsync("SessionsStop");
        await SendMessageAsync("ScheduledTasksInfoStop");
        await SendMessageAsync("ActivityLogEntryStop");
        await Task.Delay(1500, token);
        received.Clear();
        await Task.Delay(2000, token);
        Note("after stopping the subscriptions (periodic types should be gone)");

        // A subscription that starts late and is stopped before its first push.
        await SendMessageAsync("SessionsStart", "60000,60000");
        await SendMessageAsync("SessionsStop");
        await Task.Delay(1000, token);
        Note("after a late subscription stopped early");

        // Each message the server does not understand, on a connection of its own.
        foreach (var bad in new[] { "{\"MessageType\":\"NoSuchMessage\",\"Data\":\"x\"}", "{}", "{\"MessageType\":\"KeepAlive\",\"Data\":{\"odd\":1}}", "not json", "[1,2]" })
        {
            using var other = await webSocketClient.ConnectAsync(address, token);
            await other.SendAsync(Encoding.UTF8.GetBytes(bad), WebSocketMessageType.Text, true, token);
            var buffer = new byte[1 << 16];
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            wait.CancelAfter(TimeSpan.FromSeconds(3));
            var answers = new System.Collections.Generic.List<string>();
            try
            {
                while (other.State == WebSocketState.Open)
                {
                    var result = await other.ReceiveAsync(buffer, wait.Token);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        answers.Add($"close {result.CloseStatus}");
                        break;
                    }

                    answers.Add(JsonNode.Parse(buffer.AsSpan(0, result.Count))?["MessageType"]?.GetValue<string>() ?? "?");
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or System.IO.IOException or WebSocketException or ObjectDisposedException)
            {
                // The server closed it or did not answer in time; the state below says which.
            }

            recorder.Note($"sent {bad}: {string.Join(", ", answers.Where(a => a is "ForceKeepAlive" or "KeepAlive" || a.StartsWith("close", StringComparison.Ordinal)).Distinct())}; then {other.State}");
            await CloseQuietlyAsync(other);
        }

        try
        {
            await webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", token);
        }
        catch (Exception ex) when (ex is System.IO.IOException or WebSocketException or ObjectDisposedException)
        {
            // The test server may already have torn the connection down.
        }

        await stop.CancelAsync();
        try
        {
            await reader;
        }
        catch (OperationCanceledException)
        {
        }

        recorder.Verify(Suite, "flow-websocket");
    }

    /// <summary>
    /// Closes a connection the server left open with a close handshake, so the server does not
    /// later write to a disposed test socket: the server's keep-alive timer handler is async void
    /// and does not catch the IOException that gives, which ends the whole test process.
    /// </summary>
    private static async Task CloseQuietlyAsync(WebSocket socket)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
        {
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", timeout.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.IO.IOException or WebSocketException or ObjectDisposedException)
        {
            // Already gone.
        }
    }

    private static async Task ReadAsync(WebSocket webSocket, ConcurrentQueue<JsonNode> received, CancellationToken cancellationToken)
    {
        var buffer = new byte[1 << 16];
        var message = new System.IO.MemoryStream();
        while (webSocket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            WebSocketReceiveResult result;
            try
            {
                result = await webSocket.ReceiveAsync(buffer, cancellationToken);
            }
            catch (Exception ex) when (ex is OperationCanceledException or System.IO.IOException or WebSocketException or ObjectDisposedException)
            {
                // The test server tears connections down without a close frame when it stops; a
                // reader that let this escape would crash the whole test run, not fail this case.
                return;
            }

            if (result.MessageType == WebSocketMessageType.Close)
            {
                return;
            }

            await message.WriteAsync(buffer.AsMemory(0, result.Count), CancellationToken.None);
            if (result.EndOfMessage)
            {
                try
                {
                    received.Enqueue(JsonNode.Parse(message.ToArray())!);
                }
                catch (JsonException)
                {
                    received.Enqueue(new JsonObject { ["MessageType"] = "(not json)" });
                }

                message.SetLength(0);
            }
        }
    }
}
