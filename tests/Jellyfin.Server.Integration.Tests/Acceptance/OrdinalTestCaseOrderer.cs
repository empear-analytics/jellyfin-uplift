using System;
using System.Collections.Generic;
using System.Linq;
using Xunit.Sdk;
using Xunit.v3;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Runs the test cases of a class in ordinal order of method name and display name.
/// </summary>
/// <remarks>
/// The cases of an acceptance class share one server, and some leave state behind (GET
/// /Artists/Nobody creates that artist, a playback report sets a session's LastPausedDate), so a
/// later case's recording depends on the order. xUnit's default order follows unique ids that
/// hash the assembly's path, which differs between machines and so between the windows, macos
/// and linux recordings. This order is the same everywhere.
/// </remarks>
public sealed class OrdinalTestCaseOrderer : ITestCaseOrderer
{
    /// <inheritdoc />
    public IReadOnlyCollection<TTestCase> OrderTestCases<TTestCase>(IReadOnlyCollection<TTestCase> testCases)
        where TTestCase : notnull, ITestCase
        => testCases
            .OrderBy(t => t.TestMethodName, StringComparer.Ordinal)
            .ThenBy(t => t.TestCaseDisplayName, StringComparer.Ordinal)
            .ToList();
}
