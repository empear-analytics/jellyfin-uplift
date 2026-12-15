using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.Model.Dto;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the state of a stream does when the stream ends and while it is transcoded: whether it
/// closes the live stream of its media source, for a source that needs closing and one that does
/// not, with and without a live stream id on the source and on the request (blank ones too), and
/// when it ends a second time; and what it passes on of a transcode's progress. Recorded: the live
/// streams closed and the progress reports passed on.
/// </summary>
/// <remarks>
/// The stream states are made in process, as the streaming controllers make them, with a media
/// source manager and a transcode manager that only note what they are asked to do.
/// </remarks>
public sealed class StreamStateAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "StreamState";

    private readonly AcceptanceApplicationFactory _factory;

    public StreamStateAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task StreamState_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var calls = new ConcurrentQueue<string>();
        var mediaSources = DispatchProxy.Create<IMediaSourceManager, NotingProxy>();
        ((NotingProxy)(object)mediaSources).Calls = calls;
        var transcodes = DispatchProxy.Create<ITranscodeManager, NotingProxy>();
        ((NotingProxy)(object)transcodes).Calls = calls;

        string Taken()
        {
            var taken = new System.Collections.Generic.List<string>();
            while (calls.TryDequeue(out var call))
            {
                taken.Add(call);
            }

            return taken.Count == 0 ? "nothing" : string.Join("; ", taken);
        }

        StreamState State(bool requiresClosing, string? sourceStream, string? requestStream)
            => new(mediaSources, TranscodingJobType.Hls, transcodes)
            {
                MediaSource = new MediaSourceInfo { Id = "source", RequiresClosing = requiresClosing, LiveStreamId = sourceStream },
                Request = new StreamingRequestDto { LiveStreamId = requestStream }
            };

        recorder.Note("-- the stream ends");
        foreach (var (label, requiresClosing, source, request) in new (string, bool, string?, string?)[]
        {
            ("needs closing, live stream on the source only", true, "live-1", null),
            ("needs closing, live stream on the source, blank on the request", true, "live-2", "  "),
            ("needs closing, live stream on the source and on the request", true, "live-3", "live-3"),
            ("needs closing, no live stream on the source", true, null, null),
            ("needs closing, blank live stream on the source", true, " ", null),
            ("needs no closing, live stream on the source only", false, "live-4", null),
        })
        {
            var state = State(requiresClosing, source, request);
            state.Dispose();
            recorder.Note($"{label}: {Taken()}");
        }

        var twice = State(true, "live-5", null);
        twice.Dispose();
        twice.Dispose();
        recorder.Note($"needs closing, ended twice: {Taken()}");

        recorder.Note("-- a transcode's progress");
        var transcoding = State(false, null, null);
        transcoding.ReportTranscodingProgress(TimeSpan.FromSeconds(42), 23.976f, 12.5, 1_048_576, 4_000_000);
        recorder.Note($"progress: {Taken()}");
        transcoding.ReportTranscodingProgress(null, null, null, null, null);
        recorder.Note($"progress without values: {Taken()}");
        transcoding.Dispose();

        recorder.Verify(Suite, "flow-stream-state");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the proxy belongs to this suite alone.
    /// <summary>
    /// Notes each call it is given, with its values, and answers with a finished task or nothing.
    /// </summary>
    public class NotingProxy : DispatchProxy
    {
        internal ConcurrentQueue<string>? Calls { get; set; }

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            var values = string.Join(", ", (args ?? []).Select(a => a switch
            {
                null => "null",
                StreamState => "the stream state",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => a.ToString()
            }));
            Calls!.Enqueue($"{targetMethod.Name}({values})");
            return targetMethod.ReturnType == typeof(Task) ? Task.CompletedTask : null;
        }
    }
#pragma warning restore CA1034
}
