//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;

namespace RetroIO.Identity;

/// <summary>
/// Lists of allowed client addresses written as CIDR ranges, like firewall rules: <c>192.168.1.0/24</c>,
/// <c>10.0.0.5/32</c>, <c>fd00::/8</c>. Used for the TNFS server's ranges and for each user's ranges.
/// </summary>
/// <remarks>
/// An empty list allows every address. A single address with no <c>/</c> is the range of just that
/// address. An IPv4 client seen through an IPv6 socket (<c>::ffff:192.168.1.5</c>) is checked as the
/// IPv4 address it is. These ranges are a filter, not a proof of who the client is: on the local network
/// a UDP sender address can be faked.
/// </remarks>
public static class AddressRanges
{
    /// <summary>
    /// Checks every range in a list before it is saved.
    /// </summary>
    /// <param name="ranges">
    /// The ranges, or null for none.
    /// </param>
    /// <returns>
    /// Null when every range can be read, else a plain sentence that names the first bad one.
    /// </returns>
    public static string? Check(IReadOnlyList<string>? ranges)
    {
        if (ranges == null)
        {
            return null;
        }

        for (int i = 0; i < ranges.Count; i++)
        {
            string text = ranges[i] ?? string.Empty;
            if (!TryParse(text, out _))
            {
                return "'" + text + "' is not an address range. Write it like 192.168.1.0/24 or fd00::/8: an address, a slash and the number of fixed bits, with the bits after them zero.";
            }
        }

        return null;
    }

    /// <summary>
    /// Tells whether an address is allowed by a list of ranges.
    /// </summary>
    /// <param name="ranges">
    /// The ranges. Null or empty allows every address.
    /// </param>
    /// <param name="address">
    /// The client's address.
    /// </param>
    /// <returns>
    /// True when the list is empty or the address is inside one of its ranges. A range that cannot be
    /// read matches nothing, so a bad entry refuses rather than lets in.
    /// </returns>
    public static bool Contains(IReadOnlyList<string>? ranges, IPAddress address)
    {
        if (ranges == null || ranges.Count == 0)
        {
            return true;
        }

        IPAddress plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        for (int i = 0; i < ranges.Count; i++)
        {
            if (TryParse(ranges[i] ?? string.Empty, out IPNetwork network)
                && network.BaseAddress.AddressFamily == plain.AddressFamily
                && network.Contains(plain))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reads one range.
    /// </summary>
    /// <param name="text">
    /// The range as text, such as <c>192.168.1.0/24</c>, or one address.
    /// </param>
    /// <param name="network">
    /// The range read.
    /// </param>
    /// <returns>
    /// True when the text is a range whose bits after the prefix are zero, or a single address.
    /// </returns>
    private static bool TryParse(string text, out IPNetwork network)
    {
        string trimmed = text.Trim();
        if (trimmed.IndexOf('/') < 0)
        {
            if (IPAddress.TryParse(trimmed, out IPAddress? single))
            {
                int bits = single.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
                network = new IPNetwork(single, bits);
                return true;
            }

            network = default;
            return false;
        }

        // IPNetwork.TryParse on .NET 10 takes 192.168.1.5/24 and quietly drops the host bits. Such a
        // range is most likely a typing mistake, so it is refused: the address must be the range's start.
        if (!IPNetwork.TryParse(trimmed, out network)
            || !IPAddress.TryParse(trimmed.Substring(0, trimmed.IndexOf('/')), out IPAddress? start)
            || !start.Equals(network.BaseAddress))
        {
            network = default;
            return false;
        }

        return true;
    }
}
