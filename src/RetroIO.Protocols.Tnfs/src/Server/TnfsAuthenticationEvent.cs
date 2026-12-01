//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Protocols.Tnfs.Server;

/// <summary>
/// Authentication request from TNFS protocol layer
/// </summary>
public sealed class TnfsAuthenticationRequest
{
    /// <summary>
    /// Username provided in MOUNT command
    /// </summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>
    /// Password provided in MOUNT command
    /// </summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>
    /// Client IP address for audit logging
    /// </summary>
    public string ClientIP { get; set; } = string.Empty;

    /// <summary>
    /// The client's address, for checking it against the user's allowed address ranges.
    /// </summary>
    public System.Net.IPAddress ClientAddress { get; set; } = System.Net.IPAddress.None;

    /// <summary>
    /// Mount point requested
    /// </summary>
    public string MountPoint { get; set; } = string.Empty;
}

/// <summary>
/// Authentication response back to TNFS protocol layer
/// </summary>
public sealed class TnfsAuthenticationResponse
{
    /// <summary>
    /// Was authentication successful?
    /// </summary>
    public bool IsAuthenticated { get; set; }

    /// <summary>
    /// Authenticated user ID (Guid.Empty if failed)
    /// </summary>
    public Guid UserId { get; set; } = Guid.Empty;

    /// <summary>
    /// Authenticated username (for audit logging)
    /// </summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>
    /// Is authenticated user an admin (RetroIDP)?
    /// </summary>
    public bool IsAdmin { get; set; }

    /// <summary>
    /// The IDs of the groups the user belongs to, in the "D" text form of a GUID. Empty when the user
    /// belongs to no group or when authentication failed.
    /// </summary>
    public string[] Groups { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Error message if authentication failed
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Creates a response that reports a successful authentication.
    /// </summary>
    /// <param name="userId">
    /// The authenticated user ID.
    /// </param>
    /// <param name="username">
    /// The authenticated user name.
    /// </param>
    /// <param name="isAdmin">
    /// True when the user is an administrator.
    /// </param>
    /// <param name="groups">
    /// The IDs of the groups the user belongs to, or null for none.
    /// </param>
    /// <returns>
    /// A response with IsAuthenticated set to true.
    /// </returns>
    public static TnfsAuthenticationResponse Success(Guid userId, string username, bool isAdmin = false, string[]? groups = null)
    {
        return new TnfsAuthenticationResponse
        {
            IsAuthenticated = true,
            UserId = userId,
            Username = username,
            IsAdmin = isAdmin,
            Groups = groups ?? Array.Empty<string>()
        };
    }

    /// <summary>
    /// Creates a response that reports a failed authentication.
    /// </summary>
    /// <param name="errorMessage">
    /// The reason for the failure.
    /// </param>
    /// <returns>
    /// A response with IsAuthenticated set to false and an empty user ID.
    /// </returns>
    public static TnfsAuthenticationResponse Failed(string errorMessage)
    {
        return new TnfsAuthenticationResponse
        {
            IsAuthenticated = false,
            UserId = Guid.Empty,
            Username = string.Empty,
            ErrorMessage = errorMessage
        };
    }
}

/// <summary>
/// Event handler delegate for authentication requests
/// </summary>
public delegate TnfsAuthenticationResponse TnfsAuthenticateEventHandler(TnfsAuthenticationRequest request);
