using System;
using Jellyfin.Extensions;

namespace MediaBrowser.Model.Extensions;

public static partial class ContainerHelper
{
    /// <summary>
    /// Compares two containers, returning <paramref name="isNegativeList"/> if an item in <paramref name="inputContainer"/>
    /// does not exist in <paramref name="profileContainers"/>.
    /// </summary>
    /// <param name="profileContainers">The comma-delimited string being searched.
    /// If the parameter is empty or null, all containers in <paramref name="inputContainer"/> will be accepted.</param>
    /// <param name="isNegativeList">The boolean result to return if a match is not found.</param>
    /// <param name="inputContainer">The comma-delimited string being matched.</param>
    /// <returns>The result of the operation.</returns>
    public static bool ContainsContainer(string? profileContainers, bool isNegativeList, ReadOnlySpan<char> inputContainer)
    {
        if (string.IsNullOrEmpty(profileContainers))
        {
            // Empty profiles always support all containers/codecs.
            return true;
        }

        var allInputContainers = inputContainer.Split(',');
        var allProfileContainers = profileContainers.SpanSplit(',');
        foreach (var container in allInputContainers)
        {
            if (MatchesAnyProfile(container, allProfileContainers))
            {
                return !isNegativeList;
            }
        }

        return isNegativeList;
    }

    private static bool MatchesAnyProfile(ReadOnlySpan<char> container, SplitStringExtensions.Enumerator allProfileContainers)
    {
        if (!container.IsEmpty)
        {
            foreach (var profile in allProfileContainers)
            {
                if (!profile.IsEmpty && container.Equals(profile, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
