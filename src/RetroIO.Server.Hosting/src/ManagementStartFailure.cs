//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Net.Sockets;
using System.Text;

namespace RetroIO.Server.Hosting;

/// <summary>
/// Turns the error that stopped the management API from starting into one plain message for the user, with no stack
/// trace.
/// </summary>
/// <remarks>
/// C7 (Ronny, 2026-12-12): a user who cannot start the server must be told which reason it is. The two common ones are a
/// management port another program holds (Kestrel: "Failed to bind to address ...: address already in use.") and an https
/// address with no certificate (Kestrel: "Unable to configure HTTPS endpoint. No server certificate was specified, and
/// the default developer certificate could not be found or is out of date."). Both texts were read from Kestrel 10's
/// resources. Kestrel's own words are kept; this adds which addresses were tried and how to change them.
/// </remarks>
public static class ManagementStartFailure
{
    /// <summary>
    /// The exit code RetroServer ends with when its management API could not start.
    /// </summary>
    public const int ExitCode = 2;

    /// <summary>
    /// Makes the message.
    /// </summary>
    /// <param name="ex">
    /// The exception the start ended with.
    /// </param>
    /// <param name="urls">
    /// The addresses the management API was to listen on.
    /// </param>
    /// <returns>
    /// Several lines of plain text: what failed, why, and what to do.
    /// </returns>
    public static string Describe(Exception ex, string[] urls)
    {
        ArgumentNullException.ThrowIfNull(ex);
        ArgumentNullException.ThrowIfNull(urls);

        StringBuilder text = new StringBuilder();
        text.Append("RetroServer could not start its management API on ");
        text.Append(string.Join(" and ", urls));
        text.AppendLine(".");

        bool portTaken = false;
        bool certificate = false;
        Exception? current = ex;
        if (current is AggregateException aggregate && aggregate.InnerExceptions.Count == 1)
        {
            current = aggregate.InnerExceptions[0];
        }

        string reasons = string.Empty;
        while (current != null)
        {
            // Kestrel's AddressInUseException (Microsoft.AspNetCore.Connections) is matched by name, so this package does
            // not need to reference Kestrel. A plain socket error with the same meaning counts too.
            if (current.GetType().Name == "AddressInUseException"
                || (current is SocketException socket && socket.SocketErrorCode == SocketError.AddressAlreadyInUse))
            {
                portTaken = true;
            }

            if (current.Message.IndexOf("certificate", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                certificate = true;
            }

            if (reasons.IndexOf(current.Message, StringComparison.Ordinal) < 0)
            {
                reasons = reasons.Length == 0 ? current.Message : reasons + " " + current.Message;
            }

            current = current.InnerException;
        }

        text.Append("Reason: ");
        text.AppendLine(reasons);

        if (portTaken)
        {
            text.AppendLine("Another program holds that port, or another RetroServer is already running.");
            text.AppendLine("Close it, or start this one on other ports, for example --Management:Urls=http://localhost:5100;https://localhost:5101");
        }
        else if (certificate)
        {
            string https = string.Empty;
            for (int i = 0; i < urls.Length; i++)
            {
                if (urls[i].StartsWith("https:", StringComparison.OrdinalIgnoreCase))
                {
                    https = https.Length == 0 ? urls[i] : https + " and " + urls[i];
                }
            }

            text.Append("The https address ");
            text.Append(https.Length == 0 ? "(none was set)" : https);
            text.AppendLine(" needs a certificate.");
            text.AppendLine("Make one with: dotnet dev-certs https --trust");
            text.AppendLine("Or run without https, for example --Management:Urls=http://localhost:5000");
        }
        else
        {
            text.AppendLine("To use other addresses, start RetroServer with --Management:Urls=<address>;<address>");
        }

        return text.ToString();
    }
}
