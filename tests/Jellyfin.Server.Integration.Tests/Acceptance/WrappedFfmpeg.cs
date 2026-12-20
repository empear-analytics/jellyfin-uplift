using System;
using System.IO;
using System.Reflection;
using MediaBrowser.Controller.MediaEncoding;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// An ffmpeg for suites that make a media service in process: a wrapper around the stand-in of
/// <see cref="StandInFfmpegAcceptanceTests"/>. The wrapper runs the stand-in, then writes the text
/// in its stderr.txt to standard error, if there is such a file, and exits with the code in its
/// exit.txt, or with the stand-in's when that says "pass".
/// </summary>
public static class WrappedFfmpeg
{
    /// <summary>
    /// Writes the wrapper into a folder of its own, with exit.txt saying "pass".
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <param name="standIn">The path of the stand-in ffmpeg.</param>
    /// <returns>The path of the wrapper.</returns>
    internal static string Write(string folder, string standIn)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "exit.txt"), "pass");
        if (OperatingSystem.IsWindows())
        {
            var script = Path.Combine(folder, "ffmpeg.cmd");
            File.WriteAllText(script, string.Join("\r\n", new[]
            {
                "@echo off",
                // Not "call": it expands percent signs in the arguments a second time, and a
                // pattern such as %08d.jpg would take %0, the name of this script. A cmd of its
                // own, run from a command line, leaves an unknown %-name as it is.
                $"cmd /d /c \"\"{standIn}\" %*\"",
                "set code=%errorlevel%",
                "if exist \"%~dp0stderr.txt\" type \"%~dp0stderr.txt\" 1>&2",
                "set /p override=<\"%~dp0exit.txt\"",
                "if not \"%override%\"==\"pass\" exit /b %override%",
                "exit /b %code%",
            }) + "\r\n");
            return script;
        }
        else
        {
            var script = Path.Combine(folder, "ffmpeg");
            File.WriteAllText(script, string.Join("\n", new[]
            {
                "#!/bin/sh",
                $"\"{standIn}\" \"$@\"",
                "code=$?",
                "dir=$(dirname \"$0\")",
                "[ -f \"$dir/stderr.txt\" ] && cat \"$dir/stderr.txt\" >&2",
                "read override < \"$dir/exit.txt\"",
                "if [ \"$override\" != \"pass\" ]; then exit \"$override\"; fi",
                "exit $code",
            }) + "\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return script;
        }
    }

    /// <summary>
    /// Gets a media encoder that passes every call on to the server's, but names the wrapper as its ffmpeg.
    /// </summary>
    /// <param name="inner">The server's media encoder.</param>
    /// <param name="wrapper">The path of the wrapper.</param>
    /// <returns>The media encoder.</returns>
    internal static IMediaEncoder Encoder(IMediaEncoder inner, string wrapper)
    {
        var proxy = DispatchProxy.Create<IMediaEncoder, EncoderProxy>();
        ((EncoderProxy)(object)proxy).Inner = inner;
        ((EncoderProxy)(object)proxy).Path = wrapper;
        return proxy;
    }

#pragma warning disable CA1034 // Nested types should not be visible: DispatchProxy needs a type it can derive from.
    /// <summary>
    /// Passes every call on to the server's media encoder, but names the wrapper as its ffmpeg.
    /// </summary>
    public class EncoderProxy : DispatchProxy
    {
        internal IMediaEncoder? Inner { get; set; }

        internal string? Path { get; set; }

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == "get_" + nameof(IMediaEncoder.EncoderPath))
            {
                return Path;
            }

            try
            {
                return targetMethod.Invoke(Inner, args);
            }
            catch (TargetInvocationException e) when (e.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }
    }
#pragma warning restore CA1034
}
