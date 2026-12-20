using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Server.Migrations.Routines;

internal partial class RepairAlternateVersionLinks
{
    private void ResolvePrimaries(Dictionary<Guid, Guid> primaryByChild)
    {
        var resolvedPrimaries = new Dictionary<Guid, Guid>(primaryByChild.Count);

        foreach (var start in primaryByChild.Keys.ToList())
        {
            ResolvePrimaryOf(start, resolvedPrimaries, primaryByChild);
        }

        foreach (var (version, primary) in resolvedPrimaries)
        {
            if (primary.Equals(version))
            {
                // The member of a loop that was kept as the primary of its group.
                continue;
            }

            primaryByChild[version] = primary;
        }
    }

    private void ResolvePrimaryOf(Guid start, Dictionary<Guid, Guid> resolvedPrimaries, Dictionary<Guid, Guid> primaryByChild)
    {
        if (resolvedPrimaries.ContainsKey(start))
        {
            return;
        }

        var walk = WalkPrimaryChain(start, resolvedPrimaries, primaryByChild);
        var chain = walk.Chain;
        var primary = walk.Primary;

        foreach (var version in chain)
        {
            resolvedPrimaries[version] = primary;
        }
    }

    private PrimaryWalk WalkPrimaryChain(Guid start, Dictionary<Guid, Guid> resolvedPrimaries, Dictionary<Guid, Guid> primaryByChild)
    {
        var chain = new List<Guid>();
        var walked = new HashSet<Guid>();
        var current = start;
        Guid primary;

        while (true)
        {
            if (resolvedPrimaries.TryGetValue(current, out var resolved))
            {
                primary = resolved;
                break;
            }

            if (!primaryByChild.TryGetValue(current, out var next))
            {
                // Nothing is linking this one as a version of something else, so it heads the group.
                primary = current;
                break;
            }

            if (!walked.Add(current))
            {
                var loop = chain.Skip(chain.IndexOf(current)).ToList();

                // Which member heads the group is arbitrary; the lowest id keeps the repair
                // stable if the migration is ever re-run over the same data.
                primary = loop.Min();
                _logger.LogWarning(
                    "Alternate version links form a loop ({Loop}); keeping {PrimaryId} as the primary of the group.",
                    string.Join(" -> ", loop),
                    primary);

                primaryByChild.Remove(primary);
                break;
            }

            chain.Add(current);
            current = next;
        }

        return new PrimaryWalk(chain, primary);
    }

    private readonly record struct PrimaryWalk(List<Guid> Chain, Guid Primary);
}
