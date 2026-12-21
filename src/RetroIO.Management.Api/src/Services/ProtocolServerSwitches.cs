//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace RetroIO.Management.Api.Services;

/// <summary>
/// The on/off switches of the protocol servers hosted in this process, one per protocol.
/// </summary>
/// <remarks>
/// RetroServer's composition fills this while it registers the servers. A host that runs the management API on its own
/// has an empty list, and then there is nothing to switch.
/// </remarks>
public sealed class ProtocolServerSwitches
{
    /// <summary>
    /// The short name of the TNFS server.
    /// </summary>
    public const string Tnfs = "tnfs";

    /// <summary>
    /// The short name of the Econet file server.
    /// </summary>
    public const string Econet = "econet";

    /// <summary>
    /// The short name of the DriveWire server.
    /// </summary>
    public const string DriveWire = "drivewire";

    /// <summary>
    /// The short name of the COSMOS Ethernet hub (XMSG over Ethernet).
    /// </summary>
    public const string XmsgHub = "xmsghub";

    /// <summary>
    /// The short name of RetroServer's own XMSG node.
    /// </summary>
    public const string XmsgNode = "xmsgnode";

    /// <summary>
    /// The short name of the emulated dial-up ISP.
    /// </summary>
    public const string DialUp = "dialup";

    /// <summary>
    /// The short name of the X.25 switch.
    /// </summary>
    public const string X25Switch = "x25switch";

    private readonly List<ProtocolServerSwitch> _switches = new List<ProtocolServerSwitch>();
    private readonly object _lock = new object();

    /// <summary>
    /// Adds a switch.
    /// </summary>
    /// <param name="protocolSwitch">
    /// The switch.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a switch with the same name is already there.
    /// </exception>
    public void Add(ProtocolServerSwitch protocolSwitch)
    {
        ArgumentNullException.ThrowIfNull(protocolSwitch);
        lock (_lock)
        {
            if (FindLocked(protocolSwitch.Name) != null)
            {
                throw new InvalidOperationException($"There is already a switch for {protocolSwitch.Name}.");
            }

            _switches.Add(protocolSwitch);
        }
    }

    /// <summary>
    /// Gets a copy of the switches, in the order they were added.
    /// </summary>
    /// <returns>
    /// The switches.
    /// </returns>
    public ProtocolServerSwitch[] GetAll()
    {
        lock (_lock)
        {
            return _switches.ToArray();
        }
    }

    /// <summary>
    /// Finds a switch by its short name, ignoring case.
    /// </summary>
    /// <param name="name">
    /// The short name.
    /// </param>
    /// <returns>
    /// The switch, or null when that protocol is not hosted here.
    /// </returns>
    public ProtocolServerSwitch? Find(string name)
    {
        lock (_lock)
        {
            return FindLocked(name);
        }
    }

    /// <summary>
    /// Starts or stops one protocol's server to match the Enabled a settings page has just saved.
    /// </summary>
    /// <param name="context">
    /// The request, whose container holds the switches; null (a controller made by hand in a test) does nothing.
    /// </param>
    /// <param name="name">
    /// The protocol's short name.
    /// </param>
    /// <param name="enabled">
    /// The Enabled value just saved.
    /// </param>
    /// <remarks>
    /// The settings endpoints are not async, so this waits for the start or stop. ASP.NET Core has no synchronisation
    /// context, so the wait cannot lock itself up; a start returns at once, and a stop waits for the server's sockets to
    /// close, which is what the caller wants to know before the answer goes back.
    /// </remarks>
    public static void ApplySaved(HttpContext? context, string name, bool enabled)
    {
        ProtocolServerSwitches? switches = context?.RequestServices?.GetService<ProtocolServerSwitches>();
        ProtocolServerSwitch? found = switches?.Find(name);
        if (found == null)
        {
            return;
        }

        found.ApplyAsync(enabled, CancellationToken.None).GetAwaiter().GetResult();
    }

    private ProtocolServerSwitch? FindLocked(string name)
    {
        for (int i = 0; i < _switches.Count; i++)
        {
            if (string.Equals(_switches[i].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return _switches[i];
            }
        }

        return null;
    }
}
