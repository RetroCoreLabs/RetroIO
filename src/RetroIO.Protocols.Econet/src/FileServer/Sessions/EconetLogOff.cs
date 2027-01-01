//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Protocols.Econet.FileServer.Sessions;

/// <summary>
/// Logs an Econet station or user off the file server from outside its own session.
/// </summary>
/// <remarks>
/// The one routine behind <c>*FLOG</c> and <c>*LOGOFF</c>, function 0x60 sub-code 20 and the admin
/// tool's Econet log-off action, so all three end a session the same way. Each station is ended as
/// a silent <c>*BYE</c>: its open files are closed, its bulk transfers released and its session
/// dropped. The station is not told.
/// </remarks>
public static class EconetLogOff
{
    /// <summary>
    /// Logs one station off.
    /// </summary>
    /// <param name="context">
    /// The file server.
    /// </param>
    /// <param name="net">
    /// The station's network number.
    /// </param>
    /// <param name="station">
    /// The station number.
    /// </param>
    /// <returns>
    /// 1 when the station was logged on and is now off, 0 when it was not logged on.
    /// </returns>
    public static int LogOffStation(FileServerContext context, byte net, byte station)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.Sessions.IsLoggedIn(net, station))
            return 0;

        EndStation(context, net, station);
        return 1;
    }

    /// <summary>
    /// Logs off every station where a user is logged on.
    /// </summary>
    /// <param name="context">
    /// The file server.
    /// </param>
    /// <param name="username">
    /// The user name, any case; spaces at the end are ignored.
    /// </param>
    /// <returns>
    /// How many stations were logged off.
    /// </returns>
    public static int LogOffUser(FileServerContext context, string username)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(username);
        string wanted = username.Trim();
        int count = 0;
        FileServerSession[] active = context.Sessions.GetActiveSessions();
        for (int i = 0; i < active.Length; i++)
        {
            if (string.Equals(active[i].Username?.Trim(), wanted, StringComparison.OrdinalIgnoreCase))
            {
                EndStation(context, active[i].ClientNet, active[i].ClientStation);
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Logs off every station where the user with a given Econet user number is logged on.
    /// </summary>
    /// <param name="context">
    /// The file server.
    /// </param>
    /// <param name="userIndex">
    /// The user's number in the Econet user list.
    /// </param>
    /// <returns>
    /// How many stations were logged off.
    /// </returns>
    public static int LogOffUserIndex(FileServerContext context, ushort userIndex)
    {
        ArgumentNullException.ThrowIfNull(context);
        int count = 0;
        FileServerSession[] active = context.Sessions.GetActiveSessions();
        for (int i = 0; i < active.Length; i++)
        {
            Users.EconetUserProfile? profile = context.Users.GetProfile(active[i].RetroUserId);
            if (profile != null && profile.UserIndex == userIndex)
            {
                EndStation(context, active[i].ClientNet, active[i].ClientStation);
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Logs every station off.
    /// </summary>
    /// <param name="context">
    /// The file server.
    /// </param>
    /// <returns>
    /// How many stations were logged off.
    /// </returns>
    public static int LogOffAll(FileServerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        FileServerSession[] active = context.Sessions.GetActiveSessions();
        for (int i = 0; i < active.Length; i++)
            EndStation(context, active[i].ClientNet, active[i].ClientStation);

        return active.Length;
    }

    // A silent *BYE: the same teardown as BYE and as LoginCommand's implicit re-login.
    private static void EndStation(FileServerContext context, byte net, byte station)
    {
        context.Handles.CloseAllForStation(net, station);
        context.BulkTransfers.ReleaseStation(net, station);
        context.Sessions.Logout(net, station);
    }
}
