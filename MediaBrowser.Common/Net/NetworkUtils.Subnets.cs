using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using MediaBrowser.Model.Net;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Common.Net;

public static partial class NetworkUtils
{
    /// <summary>
    /// Try parsing an array of strings into <see cref="IPNetwork"/> objects, respecting exclusions.
    /// Elements without a subnet mask will be represented as <see cref="IPNetwork"/> with a single IP.
    /// </summary>
    /// <param name="values">Input string array to be parsed.</param>
    /// <param name="result">Collection of <see cref="IPNetwork"/>.</param>
    /// <param name="negated">Boolean signaling if negated or not negated values should be parsed.</param>
    /// <param name="logger">Optional logger used to warn about entries that fail to parse.</param>
    /// <returns><c>True</c> if parsing was successful.</returns>
    public static bool TryParseToSubnets(string[] values, [NotNullWhen(true)] out IReadOnlyList<IPData>? result, bool negated = false, ILogger? logger = null)
    {
        if (values is null || values.Length == 0)
        {
            result = null;
            return false;
        }

        List<IPData>? tmpResult = null;
        for (int a = 0; a < values.Length; a++)
        {
            // Skip entries whose '!' polarity doesn't match this pass
            var trimmed = values[a].AsSpan().Trim();
            if (trimmed.StartsWith('!') != negated)
            {
                continue;
            }

            if (TryParseToSubnet(values[a], out var innerResult, negated))
            {
                (tmpResult ??= []).Add(innerResult);
            }
            else
            {
                LogInvalidSubnet(logger, values[a]);
            }
        }

        result = tmpResult;
        return result is not null;
    }

    private static void LogInvalidSubnet(ILogger? logger, string value)
    {
        if (logger is null)
        {
            return;
        }

        var trimmed = value.AsSpan().Trim();
        if (trimmed.StartsWith('!'))
        {
            trimmed = trimmed[1..];
        }

        var slash = trimmed.IndexOf('/');
        if (IsPrefixOnlyIPv6Subnet(trimmed, slash))
        {
            logger.LogWarning(
                "Invalid IPv6 subnet '{Subnet}': IPv6 prefix-only notation is not supported. Use the full notation including '::' (e.g. '{Example}::/{Prefix}').",
                value,
                trimmed[..slash].ToString(),
                trimmed[(slash + 1)..].ToString());
            return;
        }

        logger.LogWarning("Invalid subnet '{Subnet}' will be ignored.", value);
    }

    /// <summary>
    /// Try parsing a string into an <see cref="IPData"/>, respecting exclusions.
    /// Inputs without a subnet mask will be represented as <see cref="IPData"/> with a single IP.
    /// </summary>
    /// <param name="value">Input string to be parsed.</param>
    /// <param name="result">An <see cref="IPData"/>.</param>
    /// <param name="negated">Boolean signaling if negated or not negated values should be parsed.</param>
    /// <returns><c>True</c> if parsing was successful.</returns>
    public static bool TryParseToSubnet(ReadOnlySpan<char> value, [NotNullWhen(true)] out IPData? result, bool negated = false)
    {
        // If multiple IP addresses are in a comma-separated string, the individual addresses may contain leading and/or trailing whitespace
        value = value.Trim();

        bool isAddressNegated = false;
        if (value.StartsWith('!'))
        {
            isAddressNegated = true;
            value = value[1..]; // Remove leading '!' character
        }

        if (isAddressNegated != negated)
        {
            result = default;
            return false;
        }

        var index = value.IndexOf('/');
        if (index != -1)
        {
            if (IPAddress.TryParse(value[..index], out var address) && IPNetwork.TryParse(value, out var subnet))
            {
                result = new IPData(address, subnet);
                return true;
            }
        }
        else
        {
            return TryParseSingleAddress(value, out result);
        }

        result = default;
        return false;
    }

    private static bool TryParseSingleAddress(ReadOnlySpan<char> value, [NotNullWhen(true)] out IPData? result)
    {
        if (IPAddress.TryParse(value, out var address))
        {
            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                result = address.Equals(IPAddress.Any) ? new IPData(IPAddress.Any, NetworkConstants.IPv4Any) : new IPData(address, new IPNetwork(address, NetworkConstants.MinimumIPv4PrefixSize));
                return true;
            }
            else if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                result = address.Equals(IPAddress.IPv6Any) ? new IPData(IPAddress.IPv6Any, NetworkConstants.IPv6Any) : new IPData(address, new IPNetwork(address, NetworkConstants.MinimumIPv6PrefixSize));
                return true;
            }
        }

        result = default;
        return false;
    }

    private static bool IsPrefixOnlyIPv6Subnet(ReadOnlySpan<char> trimmed, int slash)
    {
        return slash != -1
            && trimmed.Contains(':')
            && trimmed.IndexOf("::", StringComparison.Ordinal) == -1;
    }
}
