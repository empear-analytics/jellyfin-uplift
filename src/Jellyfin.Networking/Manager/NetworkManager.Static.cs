using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using J2N.Collections.Generic.Extensions;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Model.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using static MediaBrowser.Controller.Extensions.ConfigurationExtensions;
using IConfigurationManager = MediaBrowser.Common.Configuration.IConfigurationManager;

namespace Jellyfin.Networking.Manager;

public partial class NetworkManager
{
    /// <summary>
    /// Generate a list of all the interface ip addresses and submasks where that are in the active/unknown state.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="isIPv4Enabled">If true evaluates IPV4 type ip addresses.</param>
    /// <param name="isIPv6Enabled">If true evaluates IPV6 type ip addresses.</param>
    /// <returns>A list of all locally known up addresses and submasks that are to be considered usable.</returns>
    public static IReadOnlyList<IPData> GetInterfacesCore(ILogger logger, bool isIPv4Enabled, bool isIPv6Enabled)
    {
        logger.LogDebug("Refreshing interfaces.");

        var interfaces = new List<IPData>();
        var scan = new InterfaceScan(logger, interfaces, isIPv4Enabled, isIPv6Enabled);

        try
        {
            var nics = NetworkInterface.GetAllNetworkInterfaces()
                .Where(i => i.OperationalStatus == OperationalStatus.Up);

            foreach (NetworkInterface adapter in nics)
            {
                AddAdapterInterfaces(adapter, scan);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error obtaining interfaces.");
        }

        AddLoopbackFallbackIfEmpty(scan);

        logger.LogDebug("Discovered {NumberOfInterfaces} interfaces.", interfaces.Count);
        logger.LogDebug("Interfaces addresses: {Addresses}", interfaces.OrderByDescending(s => s.AddressFamily == AddressFamily.InterNetwork).Select(s => s.Address.ToString()));
        return interfaces;
    }

    private static void AddAdapterInterfaces(NetworkInterface adapter, InterfaceScan scan)
    {
        try
        {
            var ipProperties = adapter.GetIPProperties();

            // Populate interface list
            foreach (var info in ipProperties.UnicastAddresses)
            {
                if (scan.IsIPv4Enabled && info.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    var interfaceObject = new IPData(info.Address, new IPNetwork(info.Address, info.PrefixLength), adapter.Name)
                    {
                        Index = ipProperties.GetIPv4Properties().Index,
                        Name = adapter.Name,
                        SupportsMulticast = adapter.SupportsMulticast
                    };

                    scan.Interfaces.Add(interfaceObject);
                }
                else if (scan.IsIPv6Enabled && info.Address.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    var interfaceObject = new IPData(info.Address, new IPNetwork(info.Address, info.PrefixLength), adapter.Name)
                    {
                        Index = ipProperties.GetIPv6Properties().Index,
                        Name = adapter.Name,
                        SupportsMulticast = adapter.SupportsMulticast
                    };

                    scan.Interfaces.Add(interfaceObject);
                }
            }
        }
        catch (Exception ex)
        {
            // Ignore error, and attempt to continue.
            scan.Logger.LogError(ex, "Error encountered parsing interfaces.");
        }
    }

    private static void AddLoopbackFallbackIfEmpty(InterfaceScan scan)
    {
        // If no interfaces are found, fallback to loopback interfaces.
        if (scan.Interfaces.Count == 0)
        {
            scan.Logger.LogWarning("No interface information available. Using loopback interface(s).");

            if (scan.IsIPv4Enabled)
            {
                scan.Interfaces.Add(new IPData(IPAddress.Loopback, NetworkConstants.IPv4RFC5735Loopback, "lo"));
            }

            if (scan.IsIPv6Enabled)
            {
                scan.Interfaces.Add(new IPData(IPAddress.IPv6Loopback, NetworkConstants.IPv6RFC4291Loopback, "lo"));
            }
        }
    }

    /// <summary>
    /// Filters a list of bind addresses and exclusions on available interfaces.
    /// </summary>
    /// <param name="config">The network config to be filtered by.</param>
    /// <param name="interfaces">A list of possible interfaces to be filtered.</param>
    /// <param name="isIPv4Enabled">If true evaluates IPV4 type ip addresses.</param>
    /// <param name="isIPv6Enabled">If true evaluates IPV6 type ip addresses.</param>
    /// <returns>A list of all locally known up addresses and submasks that are to be considered usable.</returns>
    public static IReadOnlyList<IPData> FilterBindSettings(NetworkConfiguration config, IList<IPData> interfaces, bool isIPv4Enabled, bool isIPv6Enabled)
    {
        interfaces = ApplyExplicitBindAddresses(config, interfaces);

        RemoveVirtualInterfaces(config, interfaces);

        // Remove all IPv4 interfaces if IPv4 is disabled
        if (!isIPv4Enabled)
        {
            interfaces.RemoveAll(x => x.AddressFamily == AddressFamily.InterNetwork);
        }

        // Remove all IPv6 interfaces if IPv6 is disabled
        if (!isIPv6Enabled)
        {
            interfaces.RemoveAll(x => x.AddressFamily == AddressFamily.InterNetworkV6);
        }

        // Users may have complex networking configuration that multiple interfaces sharing the same IP address
        // Only return one IP for binding, and let the OS handle the rest
        return interfaces.DistinctBy(iface => iface.Address).ToList();
    }

    private static IList<IPData> ApplyExplicitBindAddresses(NetworkConfiguration config, IList<IPData> interfaces)
    {
        // Respect explicit bind addresses
        var localNetworkAddresses = config.LocalNetworkAddresses;
        if (localNetworkAddresses.Length > 0 && !string.IsNullOrWhiteSpace(localNetworkAddresses[0]))
        {
            var bindAddresses = localNetworkAddresses.Select(p => NetworkUtils.TryParseToSubnet(p, out var network)
                    ? network.Address
                    : (interfaces.Where(x => x.Name.Equals(p, StringComparison.OrdinalIgnoreCase))
                        .Select(x => x.Address)
                        .FirstOrDefault() ?? IPAddress.None))
                .Where(x => x != IPAddress.None)
                .ToHashSet();
            interfaces = interfaces.Where(x => bindAddresses.Contains(x.Address)).ToList();

            AddBoundLoopback(bindAddresses, interfaces, IPAddress.Loopback, NetworkConstants.IPv4RFC5735Loopback);
            AddBoundLoopback(bindAddresses, interfaces, IPAddress.IPv6Loopback, NetworkConstants.IPv6RFC4291Loopback);
        }

        return interfaces;
    }

    private static void AddBoundLoopback(HashSet<IPAddress> bindAddresses, IList<IPData> interfaces, IPAddress loopback, IPNetwork loopbackNetwork)
    {
        if (bindAddresses.Contains(loopback) && !interfaces.Any(i => i.Address.Equals(loopback)))
        {
            interfaces.Add(new IPData(loopback, loopbackNetwork, "lo"));
        }
    }

    private static void RemoveVirtualInterfaces(NetworkConfiguration config, IList<IPData> interfaces)
    {
        // Remove all interfaces matching any virtual machine interface prefix
        if (config.IgnoreVirtualInterfaces)
        {
            // Remove potentially existing * and split config string into prefixes
            var virtualInterfacePrefixes = config.VirtualInterfaceNames
                .Select(i => i.Replace("*", string.Empty, StringComparison.OrdinalIgnoreCase));

            // Check all interfaces for matches against the prefixes and remove them
            if (interfaces.Count > 0)
            {
                foreach (var virtualInterfacePrefix in virtualInterfacePrefixes)
                {
                    interfaces.RemoveAll(x => x.Name.StartsWith(virtualInterfacePrefix, StringComparison.OrdinalIgnoreCase));
                }
            }
        }
    }

    private static void AddSingleAddressFilters(List<IPNetwork> remoteAddressFilter, IEnumerable<string> remoteFilteredIPs)
    {
        foreach (var ip in remoteFilteredIPs)
        {
            if (IPAddress.TryParse(ip, out var ipp))
            {
                remoteAddressFilter.Add(new IPNetwork(ipp, ipp.AddressFamily == AddressFamily.InterNetwork ? NetworkConstants.MinimumIPv4PrefixSize : NetworkConstants.MinimumIPv6PrefixSize));
            }
        }
    }

    private static void AddInterfaceOverrides(List<PublishedServerUriOverride> publishedServerUrls, IReadOnlyList<IPData> ifaces, string replacement)
    {
        foreach (var iface in ifaces)
        {
            publishedServerUrls.Add(
                new PublishedServerUriOverride(
                    iface,
                    replacement,
                    true,
                    true));
        }
    }

    private static void AddAnyAddressOverrides(List<PublishedServerUriOverride> publishedServerUrls, string uri, OverrideFlags flags)
    {
        publishedServerUrls.Add(
            new PublishedServerUriOverride(
                new IPData(IPAddress.Any, NetworkConstants.IPv4Any),
                uri,
                flags.IsInternalOverride,
                flags.IsExternalOverride));
        publishedServerUrls.Add(
            new PublishedServerUriOverride(
                new IPData(IPAddress.IPv6Any, NetworkConstants.IPv6Any),
                uri,
                flags.IsInternalOverride,
                flags.IsExternalOverride));
    }

    private static bool IsBindingKnownInterfaces(string[] localNetworkAddresses, IReadOnlyList<IPData> knownInterfaces, bool individualInterfaces)
    {
        return (localNetworkAddresses.Length > 0 && !string.IsNullOrWhiteSpace(localNetworkAddresses[0]) && knownInterfaces.Count > 0) || individualInterfaces;
    }

    private static bool DisableIpv6IfUnsupported(ILogger<NetworkManager> logger, bool readIpv6)
    {
        // TODO: remove when upgrade to dotnet 11 is done
        if (readIpv6 && !Socket.OSSupportsIPv6)
        {
            logger.LogWarning("IPv6 Unsupported by OS, not listening on IPv6");
            readIpv6 = false;
        }

        return readIpv6;
    }

    private static List<IPData> GetListenAllInterfaces(IReadOnlyList<IPData> knownInterfaces, ListenFamilies families)
    {
        // No bind address and no exclusions, so listen on all interfaces.
        var result = new List<IPData>();
        if (families.ReadIpv4 && families.ReadIpv6)
        {
            // Kestrel source code shows it uses Sockets.DualMode - so this also covers IPAddress.Any by default
            result.Add(new IPData(IPAddress.IPv6Any, NetworkConstants.IPv6Any));
        }
        else if (families.ReadIpv4)
        {
            result.Add(new IPData(IPAddress.Any, NetworkConstants.IPv4Any));
        }
        else if (families.ReadIpv6)
        {
            // Cannot use IPv6Any as Kestrel will bind to IPv4 addresses too.
            foreach (var iface in knownInterfaces)
            {
                if (iface.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    result.Add(iface);
                }
            }
        }

        return result;
    }

    private static bool IsUsableOverride(IPData? intf, PublishedServerUriOverride data)
    {
        return intf?.Address is not null
            || (data.Data.AddressFamily == AddressFamily.InterNetwork && data.Data.Address.Equals(IPAddress.Any))
            || (data.Data.AddressFamily == AddressFamily.InterNetworkV6 && data.Data.Address.Equals(IPAddress.IPv6Any));
    }

    private readonly record struct InterfaceScan(ILogger Logger, List<IPData> Interfaces, bool IsIPv4Enabled, bool IsIPv6Enabled);

    private readonly record struct OverrideFlags(bool IsInternalOverride, bool IsExternalOverride);

    private readonly record struct ListenFamilies(bool ReadIpv4, bool ReadIpv6);
}
