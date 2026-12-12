using System;
using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Compares a value with its recording for the current operating system, or records it.
/// </summary>
internal static class RecordedOutput
{
    private static readonly bool _record = Environment.GetEnvironmentVariable("JELLYFIN_ACCEPTANCE_RECORD") == "1";

    public static void Verify(string suite, string caseId, string actual, [CallerFilePath] string callerPath = "")
    {
        var os = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
        var directory = Path.Join(Path.GetDirectoryName(callerPath), "Recorded", suite, os);
        var file = Path.Join(directory, caseId + ".txt");

        if (_record)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(file, actual + "\n");
            return;
        }

        if (!File.Exists(file))
        {
            Assert.Skip($"No recording for {os}: {file}. Record with JELLYFIN_ACCEPTANCE_RECORD=1.");
        }

        // Git checks recordings out with LF line endings (.gitattributes), while some responses,
        // such as converted subtitles, carry CRLF: compare without regard to line endings.
        var expected = File.ReadAllText(file).ReplaceLineEndings("\n").TrimEnd('\n');
        actual = actual.ReplaceLineEndings("\n");

        // Set JELLYFIN_ACCEPTANCE_ACTUAL_DIR to a folder to get what a failing case gave there, to
        // diff it with its recording.
        var actualDirectory = Environment.GetEnvironmentVariable("JELLYFIN_ACCEPTANCE_ACTUAL_DIR");
        if (!string.IsNullOrEmpty(actualDirectory) && expected != actual)
        {
            Directory.CreateDirectory(Path.Join(actualDirectory, suite));
            File.WriteAllText(Path.Join(actualDirectory, suite, caseId + ".txt"), actual + "\n");
        }

        Assert.Equal(expected, actual);
    }
}
