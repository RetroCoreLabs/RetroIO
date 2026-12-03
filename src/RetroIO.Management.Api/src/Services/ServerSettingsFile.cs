//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text.Json;
using Microsoft.Extensions.Logging;
using RetroIO.Management.Contracts;

namespace RetroIO.Management.Api.Services;

/// <summary>
/// Reads, writes and applies server-settings.json, the general server settings (LogLevel and
/// MaxLogEntries).
/// </summary>
/// <remarks>
/// Until 2026-12-03 only the management API's settings page read and wrote this file, and nothing in
/// the server used it, so a change there did nothing. The server now reads it at start
/// (<see cref="ManagementApiExtensions.AddRetroManagementApi"/>) and a change through the API is
/// applied at once. LogLevel and MaxLogEntries drive the in-memory log buffer the Logs page reads.
/// The AutoStart it once held was removed on 2026-12-03: each protocol's Enabled in its own config is
/// the switch for that server. A file that still has an AutoStart field is read without error and the
/// field is dropped at the next save.
/// </remarks>
public static class ServerSettingsFile
{
    /// <summary>
    /// The file name, inside the per-user config folder.
    /// </summary>
    public const string FileName = "server-settings.json";

    /// <summary>
    /// The log level used when the file does not exist.
    /// </summary>
    public const string DefaultLogLevel = "Information";

    /// <summary>
    /// The number of log entries kept when the file does not exist.
    /// </summary>
    public const int DefaultMaxLogEntries = 1000;

    /// <summary>
    /// Gets the per-user config folder the file lives in: Documents\RetroFS\config on Windows, and
    /// $XDG_DATA_HOME/retrofs/config (or ~/.local/share/retrofs/config) elsewhere.
    /// </summary>
    /// <returns>
    /// The folder path. It may not exist yet.
    /// </returns>
    public static string GetDefaultFolder()
    {
        if (OperatingSystem.IsWindows())
        {
            string documentsPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            return Path.Combine(documentsPath, "RetroFS", "config");
        }

        string homeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string? xdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");

        if (string.IsNullOrEmpty(xdgDataHome))
        {
            xdgDataHome = Path.Combine(homeDir, ".local", "share");
        }

        return Path.Combine(xdgDataHome, "retrofs", "config");
    }

    /// <summary>
    /// Returns whether the file exists in a folder.
    /// </summary>
    /// <param name="folder">
    /// The config folder.
    /// </param>
    /// <returns>
    /// True when the file is there.
    /// </returns>
    public static bool Exists(string folder)
    {
        return File.Exists(Path.Combine(folder, FileName));
    }

    /// <summary>
    /// Reads the file, or returns the defaults when it does not exist.
    /// </summary>
    /// <param name="folder">
    /// The config folder.
    /// </param>
    /// <returns>
    /// The settings.
    /// </returns>
    public static ServerSettingsDto Load(string folder)
    {
        string path = Path.Combine(folder, FileName);

        if (!File.Exists(path))
        {
            return new ServerSettingsDto
            {
                LogLevel = DefaultLogLevel,
                MaxLogEntries = DefaultMaxLogEntries
            };
        }

        string json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<ServerSettingsDto>(json) ?? new ServerSettingsDto();
    }

    /// <summary>
    /// Writes the file, creating the folder when needed.
    /// </summary>
    /// <param name="folder">
    /// The config folder.
    /// </param>
    /// <param name="settings">
    /// The settings to write.
    /// </param>
    public static void Save(string folder, ServerSettingsDto settings)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, FileName);
        string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
    }

    /// <summary>
    /// Checks the values that the server uses, without applying them.
    /// </summary>
    /// <param name="logLevel">
    /// The log level name, or null when it is not being changed.
    /// </param>
    /// <param name="maxLogEntries">
    /// The number of log entries, or null when it is not being changed.
    /// </param>
    /// <returns>
    /// Null when both are usable, otherwise a message that says what is wrong.
    /// </returns>
    public static string? Validate(string? logLevel, int? maxLogEntries)
    {
        if (logLevel != null)
        {
            LogLevel parsed;
            if (!TryParseLevel(logLevel, out parsed))
            {
                return "LogLevel '" + logLevel + "' is not a log level (Trace, Debug, Information, Warning, Error, Critical, None).";
            }
        }

        if (maxLogEntries.HasValue && maxLogEntries.Value < 1)
        {
            return "MaxLogEntries must be at least 1.";
        }

        return null;
    }

    /// <summary>
    /// Applies LogLevel and MaxLogEntries to the in-memory log buffer.
    /// </summary>
    /// <param name="settings">
    /// The settings.
    /// </param>
    /// <param name="logProvider">
    /// The buffer the Logs page reads.
    /// </param>
    /// <returns>
    /// Null when both values were applied, otherwise a message naming each value that was not usable
    /// and so was left as it was.
    /// </returns>
    public static string? Apply(ServerSettingsDto settings, InMemoryLogProvider logProvider)
    {
        string? problem = null;

        LogLevel level;
        if (TryParseLevel(settings.LogLevel, out level))
        {
            logProvider.MinimumLevel = level;
        }
        else
        {
            problem = "LogLevel '" + settings.LogLevel + "' is not a log level; the buffer keeps "
                + logProvider.MinimumLevel + ".";
        }

        if (settings.MaxLogEntries >= 1)
        {
            logProvider.MaxEntries = settings.MaxLogEntries;
        }
        else
        {
            string message = "MaxLogEntries " + settings.MaxLogEntries + " is less than 1; the buffer keeps "
                + logProvider.MaxEntries + ".";
            problem = problem == null ? message : problem + " " + message;
        }

        return problem;
    }

    // A name only, never a number: Enum.TryParse would also take "7" or "-1".
    private static bool TryParseLevel(string? text, out LogLevel level)
    {
        level = LogLevel.Information;
        if (string.IsNullOrWhiteSpace(text) || char.IsDigit(text[0]) || text[0] == '-')
        {
            return false;
        }

        return Enum.TryParse(text, true, out level) && Enum.IsDefined(level);
    }
}
