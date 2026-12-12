//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using RetroIO.Server.Hosting;

namespace RetroIO.Management.Api.Tests;

/// <summary>
/// C7 (Ronny, 2026-12-12): when RetroServer's management API cannot start, the user gets one clear message that names
/// the address, and an exit code, never a stack trace. Shown with a real Kestrel start on a port another socket holds.
/// </summary>
[TestFixture]
public sealed class ManagementStartFailureTests
{
    [Test]
    public async Task ATakenManagementPort_GivesAMessageThatNamesTheAddress_AndHowToMoveIt()
    {
        TcpListener holder = new TcpListener(IPAddress.Loopback, 0);
        holder.Start();
        int port = ((IPEndPoint)holder.LocalEndpoint).Port;
        string url = "http://127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Exception? thrown = null;
        try
        {
            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls(url);
            await using WebApplication app = builder.Build();
            try
            {
                await app.StartAsync();
            }
            catch (Exception ex)
            {
                thrown = ex;
            }
        }
        finally
        {
            holder.Stop();
        }

        Assert.That(thrown, Is.Not.Null, "Kestrel must refuse a port another socket holds");
        string text = ManagementStartFailure.Describe(thrown!, new[] { url });

        Assert.That(text, Does.Contain(url), "the message names the address");
        Assert.That(text, Does.Contain("already in use"), "the message says why");
        Assert.That(text, Does.Contain("--Management:Urls"), "the message says how to use another port");
        Assert.That(text, Does.Not.Contain(" at "), "no stack trace");
        Assert.That(ManagementStartFailure.ExitCode, Is.Not.EqualTo(0));
    }

    [Test]
    public void ACertificateProblem_SaysItIsTheHttpsAddress_AndHowToFixIt()
    {
        // The text Kestrel 10 throws when no certificate is set and the developer one is missing, read from
        // Microsoft.AspNetCore.Server.Kestrel.Core.dll's resources (2026-12-12). It cannot be made on demand on a machine
        // that has the developer certificate, so the exception is built here with that text.
        InvalidOperationException missing = new InvalidOperationException(
            "Unable to configure HTTPS endpoint. No server certificate was specified, and the default developer certificate "
            + "could not be found or is out of date.");
        string text = ManagementStartFailure.Describe(missing, new[] { "http://localhost:5000", "https://localhost:5001" });

        Assert.That(text, Does.Contain("https://localhost:5001"), "the message names the https address");
        Assert.That(text, Does.Contain("dotnet dev-certs https"), "the message says how to make a certificate");
        Assert.That(text, Does.Contain("--Management:Urls"), "and how to run without https");
    }
}
