//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text.Json;
using Microsoft.Extensions.Configuration;
using RetroIO.Server.Hosting.Configuration;

namespace RetroIO.Server.Hosting;

/// <summary>
/// Loads the TNFS and Econet server settings from JSON files and application configuration.
/// </summary>
public static class ProtocolConfigurationLoader
{
    /// <summary>
    /// The file name of the TNFS settings inside the RetroFS data folder.
    /// </summary>
    public const string TnfsConfigurationFileName = "tnfs-config.json";

    /// <summary>
    /// The file name of the Econet settings inside the RetroFS data folder.
    /// </summary>
    public const string EconetConfigurationFileName = "econet-config.json";

    /// <summary>
    /// The file name of the DriveWire settings inside the RetroFS data folder.
    /// </summary>
    public const string DriveWireConfigurationFileName = "drivewire-config.json";

    /// <summary>
    /// Reads one settings file exactly as stored, without the command-line overrides, for the admin pages.
    /// </summary>
    /// <typeparam name="T">
    /// The settings type.
    /// </typeparam>
    /// <param name="retroFsPath">
    /// The data folder.
    /// </param>
    /// <param name="fileName">
    /// One of the file name constants here.
    /// </param>
    /// <param name="defaults">
    /// What a missing or empty file means.
    /// </param>
    /// <returns>
    /// The settings in the file, or the defaults.
    /// </returns>
    /// <remarks>
    /// The admin pages show and change what is IN the file - the thing that applies at the next start - not
    /// what a command-line switch laid over it for this run.
    /// </remarks>
    public static T ReadSettingsFile<T>(string retroFsPath, string fileName, Func<T> defaults)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(defaults);
        string path = Path.Combine(retroFsPath, fileName);
        if (!File.Exists(path))
        {
            return defaults();
        }

        return JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? defaults();
    }

    /// <summary>
    /// Writes one settings file, whole, for the admin pages. The change applies the next time RetroServer starts.
    /// </summary>
    /// <typeparam name="T">
    /// The settings type.
    /// </typeparam>
    /// <param name="retroFsPath">
    /// The data folder; made when missing.
    /// </param>
    /// <param name="fileName">
    /// One of the file name constants here.
    /// </param>
    /// <param name="settings">
    /// The settings.
    /// </param>
    public static void SaveSettingsFile<T>(string retroFsPath, string fileName, T settings)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(settings);
        Directory.CreateDirectory(retroFsPath);
        string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(retroFsPath, fileName), json);
    }

    /// <summary>
    /// Loads the TNFS settings from tnfs-config.json, applies overrides from the application configuration, and writes the file only when it did not exist.
    /// </summary>
    /// <remarks>
    /// When the file is missing or cannot be read, the defaults are used. The keys Tnfs:RootDirectory, Tnfs:UdpPort and Tnfs:TcpPort override the loaded values when they are set. The file is written only when it was missing (with the overrides included), and then "Created default" is printed. An existing file, even one that could not be read, is never overwritten. A failed write is only reported on the console.
    /// </remarks>
    /// <param name="retroFsPath">
    /// The folder that holds the JSON file.
    /// </param>
    /// <param name="configuration">
    /// The application configuration with the optional overrides.
    /// </param>
    /// <returns>
    /// The TNFS settings.
    /// </returns>
    public static TnfsServerConfiguration LoadTnfsConfiguration(string retroFsPath, IConfiguration configuration)
    {
        string configPath = Path.Combine(retroFsPath, TnfsConfigurationFileName);
        bool existed = File.Exists(configPath);
        TnfsServerConfiguration config;

        if (existed)
        {
            try
            {
                string json = File.ReadAllText(configPath);
                TnfsServerConfiguration? loaded = JsonSerializer.Deserialize<TnfsServerConfiguration>(json);
                config = loaded ?? TnfsServerConfiguration.GetDefault();
                KeepOldSwitch(json, configPath, config, c => c.Enabled = true, "TNFS");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to load TNFS configuration: {ex.Message}");
                Console.WriteLine("Using default configuration...");
                config = TnfsServerConfiguration.GetDefault();
            }
        }
        else
        {
            config = TnfsServerConfiguration.GetDefault();
        }

        // The new file gets the file's own values, before the overrides: an override is for this run only
        // (see LoadDialUpConfiguration, where this was found 2026-11-23).
        if (!existed)
        {
            SaveConfiguration(configPath, config, "TNFS");
        }

        ApplyTnfsOverrides(configuration, config);

        return config;
    }

    /// <summary>
    /// Loads the Econet settings from econet-config.json, applies overrides from the application configuration, and writes the file only when it did not exist.
    /// </summary>
    /// <remarks>
    /// When the file is missing or cannot be read, the defaults are used. The keys Econet:RootDirectory and Econet:UdpPort override the loaded values when they are set. The file is written only when it was missing (with the overrides included), and then "Created default" is printed. An existing file, even one that could not be read, is never overwritten. A failed write is only reported on the console.
    /// </remarks>
    /// <param name="retroFsPath">
    /// The folder that holds the JSON file.
    /// </param>
    /// <param name="configuration">
    /// The application configuration with the optional overrides.
    /// </param>
    /// <returns>
    /// The Econet settings.
    /// </returns>
    public static EconetServerConfiguration LoadEconetConfiguration(string retroFsPath, IConfiguration configuration)
    {
        string configPath = Path.Combine(retroFsPath, EconetConfigurationFileName);
        bool existed = File.Exists(configPath);
        EconetServerConfiguration config;

        if (existed)
        {
            try
            {
                string json = File.ReadAllText(configPath);
                config = JsonSerializer.Deserialize<EconetServerConfiguration>(json) ?? EconetServerConfiguration.GetDefault();
                KeepOldSwitch(json, configPath, config, c => c.Enabled = true, "Econet");
                NoteRetiredEconetDialect(json, configPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to load Econet configuration: {ex.Message}");
                Console.WriteLine("Using default configuration...");
                config = EconetServerConfiguration.GetDefault();
            }
        }
        else
        {
            config = EconetServerConfiguration.GetDefault();
        }

        // The new file gets the file's own values, before the overrides: an override is for this run only
        // (see LoadDialUpConfiguration, where this was found 2026-11-23).
        if (!existed)
        {
            SaveConfiguration(configPath, config, "Econet");
        }

        ApplyEconetOverrides(configuration, config);

        return config;
    }

    /// <summary>
    /// Loads the DriveWire settings from drivewire-config.json, applies overrides from the application configuration, and writes the file only when it did not exist.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When the file is missing or cannot be read, the defaults are used. The file is written only when it was missing (with the overrides included). An existing file is never overwritten.
    /// </para>
    /// <para>
    /// The keys DriveWire:Enabled, DriveWire:Port, DriveWire:BindAddress and DriveWire:TransactionTimeoutMilliseconds override the loaded values. A drive is set with DriveWire:Drives:N:Path and DriveWire:Drives:N:ReadOnly, where N is the drive number; it replaces any drive with that number from the file.
    /// </para>
    /// </remarks>
    /// <param name="retroFsPath">
    /// The folder that holds the JSON file.
    /// </param>
    /// <param name="configuration">
    /// The application configuration with the optional overrides.
    /// </param>
    /// <returns>
    /// The DriveWire settings.
    /// </returns>
    public static DriveWireServerConfiguration LoadDriveWireConfiguration(string retroFsPath, IConfiguration configuration)
    {
        string configPath = Path.Combine(retroFsPath, DriveWireConfigurationFileName);
        bool existed = File.Exists(configPath);
        DriveWireServerConfiguration config;

        if (existed)
        {
            try
            {
                string json = File.ReadAllText(configPath);
                config = JsonSerializer.Deserialize<DriveWireServerConfiguration>(json) ?? DriveWireServerConfiguration.GetDefault();
                KeepOldSwitch(json, configPath, config, c => c.Enabled = true, "DriveWire");
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                Console.WriteLine($"Failed to load DriveWire configuration: {ex.Message}");
                Console.WriteLine("Using default configuration...");
                config = DriveWireServerConfiguration.GetDefault();
            }
        }
        else
        {
            config = DriveWireServerConfiguration.GetDefault();
        }

        // The new file gets the file's own values, before the overrides: an override is for this run only
        // (see LoadDialUpConfiguration, where this was found 2026-11-23).
        if (!existed)
        {
            SaveConfiguration(configPath, config, "DriveWire");
        }

        ApplyDriveWireOverrides(configuration, config);

        return config;
    }

    /// <summary>
    /// Loads the COSMOS Ethernet hub settings from xmsghub-config.json, applies overrides from the application configuration, and writes the file only when it did not exist.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Works like <see cref="LoadDriveWireConfiguration"/>: missing or unreadable file means the defaults (hub off), and an existing file is never overwritten here.
    /// </para>
    /// <para>
    /// The keys XmsgHub:Enabled, XmsgHub:Port, XmsgHub:BindAddress, XmsgHub:Uplink, XmsgHub:CaptureFile, XmsgHub:FrameBufferSize, XmsgHub:LogBufferSize, XmsgHub:StatusIntervalSeconds, XmsgHub:UplinkLoginUser, XmsgHub:UplinkLoginPassword, XmsgHub:TlsEnabled, XmsgHub:TlsPort, XmsgHub:TlsBindAddress, XmsgHub:TlsCertificatePath and XmsgHub:TlsCertificatePassword override the loaded values.
    /// </para>
    /// </remarks>
    /// <param name="retroFsPath">
    /// The folder that holds the JSON file.
    /// </param>
    /// <param name="configuration">
    /// The application configuration with the optional overrides.
    /// </param>
    /// <returns>
    /// The hub settings.
    /// </returns>
    public static XmsgHubServerConfiguration LoadXmsgHubConfiguration(string retroFsPath, IConfiguration configuration)
    {
        string configPath = Path.Combine(retroFsPath, XmsgHubConfigurationFileName);
        bool existed = File.Exists(configPath);
        XmsgHubServerConfiguration config;

        if (existed)
        {
            try
            {
                string json = File.ReadAllText(configPath);
                config = JsonSerializer.Deserialize<XmsgHubServerConfiguration>(json) ?? XmsgHubServerConfiguration.GetDefault();
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                Console.WriteLine($"Failed to load XMSG hub configuration: {ex.Message}");
                Console.WriteLine("Using default configuration...");
                config = XmsgHubServerConfiguration.GetDefault();
            }
        }
        else
        {
            config = XmsgHubServerConfiguration.GetDefault();
        }

        // The new file gets the file's own values, before the overrides: an override is for this run only
        // (see LoadDialUpConfiguration, where this was found 2026-11-23).
        if (!existed)
        {
            SaveConfiguration(configPath, config, "XMSG hub");
        }

        ApplyXmsgHubOverrides(configuration, config);

        return config;
    }

    /// <summary>
    /// Loads the dial-up ISP settings from dialup-config.json, applies overrides from the application configuration, and writes the file only when it did not exist.
    /// </summary>
    /// <remarks>
    /// Works like <see cref="LoadXmsgHubConfiguration"/>. The keys DialUp:Enabled, DialUp:Port, DialUp:BindAddress, DialUp:MaxCalls,
    /// DialUp:Network, DialUp:PrefixLength and DialUp:Greeting override the loaded values.
    /// </remarks>
    /// <param name="retroFsPath">
    /// The folder that holds the JSON file.
    /// </param>
    /// <param name="configuration">
    /// The application configuration with the optional overrides.
    /// </param>
    /// <returns>
    /// The dial-up settings.
    /// </returns>
    public static DialUpServerConfiguration LoadDialUpConfiguration(string retroFsPath, IConfiguration configuration)
    {
        string configPath = Path.Combine(retroFsPath, DialUpConfigurationFileName);
        bool existed = File.Exists(configPath);
        DialUpServerConfiguration config;

        if (existed)
        {
            try
            {
                string json = File.ReadAllText(configPath);
                config = JsonSerializer.Deserialize<DialUpServerConfiguration>(json) ?? DialUpServerConfiguration.GetDefault();
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                Console.WriteLine($"Failed to load dial-up configuration: {ex.Message}");
                Console.WriteLine("Using default configuration...");
                config = DialUpServerConfiguration.GetDefault();
            }
        }
        else
        {
            config = DialUpServerConfiguration.GetDefault();
        }

        // The new file gets the file's own values, BEFORE the command-line overrides: an override is
        // for this run only. Found 2026-11-23: with the overrides applied first, one test run with
        // --DialUp:Enabled=true wrote Enabled true into a new file, and the ISP then started on every run.
        if (!existed)
        {
            SaveConfiguration(configPath, config, "dial-up");
        }

        ApplyDialUpOverrides(configuration, config);

        return config;
    }

    /// <summary>
    /// The file name of the dial-up settings inside the RetroFS data folder.
    /// </summary>
    public const string DialUpConfigurationFileName = "dialup-config.json";

    private static void ApplyDialUpOverrides(IConfiguration configuration, DialUpServerConfiguration config)
    {
        string? enabled = configuration["DialUp:Enabled"];
        if (!string.IsNullOrEmpty(enabled) && bool.TryParse(enabled, out bool isEnabled))
            config.Enabled = isEnabled;

        string? port = configuration["DialUp:Port"];
        if (!string.IsNullOrEmpty(port) && int.TryParse(port, out int portNumber))
            config.Port = portNumber;

        string? bindAddress = configuration["DialUp:BindAddress"];
        if (!string.IsNullOrEmpty(bindAddress))
            config.BindAddress = bindAddress;

        string? maxCalls = configuration["DialUp:MaxCalls"];
        if (!string.IsNullOrEmpty(maxCalls) && int.TryParse(maxCalls, out int calls))
            config.MaxCalls = calls;

        string? network = configuration["DialUp:Network"];
        if (!string.IsNullOrEmpty(network))
            config.Network = network;

        string? prefix = configuration["DialUp:PrefixLength"];
        if (!string.IsNullOrEmpty(prefix) && int.TryParse(prefix, out int prefixLength))
            config.PrefixLength = prefixLength;

        string? greeting = configuration["DialUp:Greeting"];
        if (!string.IsNullOrEmpty(greeting))
            config.Greeting = greeting;
    }

    /// <summary>
    /// Loads the X.25 switch settings from x25switch-config.json, applies overrides from the application configuration, and writes the file only when it did not exist.
    /// </summary>
    /// <remarks>
    /// Works like <see cref="LoadDialUpConfiguration"/>. The keys X25Switch:Enabled, X25Switch:ConfigFile and
    /// X25Switch:BindAddress override the loaded values.
    /// </remarks>
    /// <param name="retroFsPath">
    /// The folder that holds the JSON file.
    /// </param>
    /// <param name="configuration">
    /// The application configuration with the optional overrides.
    /// </param>
    /// <returns>
    /// The X.25 switch settings.
    /// </returns>
    public static X25SwitchServerConfiguration LoadX25SwitchConfiguration(string retroFsPath, IConfiguration configuration)
    {
        string configPath = Path.Combine(retroFsPath, X25SwitchConfigurationFileName);
        bool existed = File.Exists(configPath);
        X25SwitchServerConfiguration config;

        if (existed)
        {
            try
            {
                string json = File.ReadAllText(configPath);
                config = JsonSerializer.Deserialize<X25SwitchServerConfiguration>(json) ?? X25SwitchServerConfiguration.GetDefault();
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                Console.WriteLine($"Failed to load X.25 switch configuration: {ex.Message}");
                Console.WriteLine("Using default configuration...");
                config = X25SwitchServerConfiguration.GetDefault();
            }
        }
        else
        {
            config = X25SwitchServerConfiguration.GetDefault();
        }

        // The new file gets the file's own values, BEFORE the command-line overrides: an override is for this
        // run only (see LoadDialUpConfiguration, where this was found 2026-11-23).
        if (!existed)
        {
            SaveConfiguration(configPath, config, "X.25 switch");
        }

        ApplyX25SwitchOverrides(configuration, config);

        return config;
    }

    /// <summary>
    /// The file name of the X.25 switch settings inside the RetroFS data folder.
    /// </summary>
    public const string X25SwitchConfigurationFileName = "x25switch-config.json";

    private static void ApplyX25SwitchOverrides(IConfiguration configuration, X25SwitchServerConfiguration config)
    {
        string? enabled = configuration["X25Switch:Enabled"];
        if (!string.IsNullOrEmpty(enabled) && bool.TryParse(enabled, out bool isEnabled))
            config.Enabled = isEnabled;

        string? configFile = configuration["X25Switch:ConfigFile"];
        if (!string.IsNullOrEmpty(configFile))
            config.ConfigFile = configFile;

        string? bindAddress = configuration["X25Switch:BindAddress"];
        if (!string.IsNullOrEmpty(bindAddress))
            config.BindAddress = bindAddress;
    }

    /// <summary>
    /// The file name of the hub settings inside the RetroFS data folder.
    /// </summary>
    public const string XmsgHubConfigurationFileName = "xmsghub-config.json";

    /// <summary>
    /// Writes the hub settings to xmsghub-config.json, replacing the file.
    /// </summary>
    /// <param name="retroFsPath">
    /// The folder that holds the JSON file.
    /// </param>
    /// <param name="config">
    /// The settings to write.
    /// </param>
    /// <remarks>
    /// Used by the management API when the settings are changed from the admin UI. The new values take effect the next time
    /// the server starts, the same as editing the file by hand.
    /// </remarks>
    /// <exception cref="IOException">
    /// Thrown when the file cannot be written.
    /// </exception>
    public static void SaveXmsgHubConfiguration(string retroFsPath, XmsgHubServerConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        string configPath = Path.Combine(retroFsPath, XmsgHubConfigurationFileName);
        string json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(configPath, json);
    }

    /// <summary>
    /// The file name of RetroServer's XMSG node settings inside the RetroFS data folder.
    /// </summary>
    public const string XmsgNodeConfigurationFileName = "xmsgnode-config.json";

    /// <summary>
    /// The file holding the traffic limits and the audit log settings.
    /// </summary>
    public const string SecurityConfigurationFileName = "security-config.json";

    /// <summary>
    /// Loads RetroServer's XMSG node settings from xmsgnode-config.json, writing the defaults there when the file is missing.
    /// </summary>
    /// <remarks>
    /// Works like <see cref="LoadXmsgHubConfiguration"/>: a missing or unreadable file means the defaults (node off), and
    /// an existing file is never overwritten here. The keys XmsgNode:Enabled, XmsgNode:SystemNumber,
    /// XmsgNode:PeerSystemNumber, XmsgNode:EthernetEnabled, XmsgNode:Ethernet, XmsgNode:HdlcTcpEnabled, XmsgNode:HdlcTcpMode,
    /// XmsgNode:HdlcSerialEnabled, XmsgNode:HdlcHost, XmsgNode:HdlcPort, XmsgNode:HdlcMaxLines, XmsgNode:HdlcIdleSeconds, XmsgNode:HdlcAnnounceRestart, XmsgNode:ReachedThrough,
    /// XmsgNode:SerialPort, XmsgNode:SerialSpeed, XmsgNode:FrameLogEnabled, XmsgNode:FrameLogPath, XmsgNode:FrameLogMaxBytes,
    /// XmsgNode:FrameLogFiles, XmsgNode:ProgramBindAddress, XmsgNode:ProgramPort, XmsgNode:ConsolePort, XmsgNode:ConsoleBindAddress, XmsgNode:ConsoleMaxUsers, XmsgNode:ProgramToken, XmsgNode:ProgramLogMinimum, XmsgNode:Motd, XmsgNode:RemoteNames, XmsgNode:HdlcLinks, XmsgNode:HdlcBindAddress, XmsgNode:HdlcLoginUser, XmsgNode:HdlcLoginPassword, XmsgNode:TlsCertificatePath, XmsgNode:TlsCertificatePassword and XmsgNode:ProgramTlsEnabled
    /// override the loaded values.
    /// </remarks>
    /// <param name="retroFsPath">
    /// The folder that holds the JSON file.
    /// </param>
    /// <param name="configuration">
    /// The application configuration with the optional overrides.
    /// </param>
    /// <returns>
    /// The node settings.
    /// </returns>
    public static XmsgNodeServerConfiguration LoadXmsgNodeConfiguration(string retroFsPath, IConfiguration configuration)
    {
        string configPath = Path.Combine(retroFsPath, XmsgNodeConfigurationFileName);
        bool existed = File.Exists(configPath);
        XmsgNodeServerConfiguration config;

        if (existed)
        {
            try
            {
                string json = File.ReadAllText(configPath);
                config = JsonSerializer.Deserialize<XmsgNodeServerConfiguration>(json) ?? XmsgNodeServerConfiguration.GetDefault();

                // A switch the file does not name is off; a file with none gets the defaults.
                config.ResolveLinks();
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                Console.WriteLine($"Failed to load XMSG node configuration: {ex.Message}");
                Console.WriteLine("Using default configuration...");
                config = XmsgNodeServerConfiguration.GetDefault();
            }
        }
        else
        {
            config = XmsgNodeServerConfiguration.GetDefault();
        }

        // The new file gets the file's own values, before the overrides: an override is for this run only
        // (see LoadDialUpConfiguration, where this was found 2026-11-23).
        if (!existed)
        {
            SaveConfiguration(configPath, config, "XMSG node");
        }

        ApplyXmsgNodeOverrides(configuration, config);

        return config;
    }

    private static void ApplyXmsgNodeOverrides(IConfiguration configuration, XmsgNodeServerConfiguration config)
    {
        string? enabled = configuration["XmsgNode:Enabled"];
        if (!string.IsNullOrEmpty(enabled) && bool.TryParse(enabled, out bool isEnabled))
            config.Enabled = isEnabled;

        string? self = configuration["XmsgNode:SystemNumber"];
        if (!string.IsNullOrEmpty(self) && int.TryParse(self, out int selfNumber))
            config.SystemNumber = selfNumber;

        string? peer = configuration["XmsgNode:PeerSystemNumber"];
        if (!string.IsNullOrEmpty(peer) && int.TryParse(peer, out int peerNumber))
            config.PeerSystemNumber = peerNumber;

        string? ethernet = configuration["XmsgNode:Ethernet"];
        if (!string.IsNullOrEmpty(ethernet))
            config.Ethernet = ethernet;

        // The link switches.
        string? ethernetEnabled = configuration["XmsgNode:EthernetEnabled"];
        if (!string.IsNullOrEmpty(ethernetEnabled) && bool.TryParse(ethernetEnabled, out bool ethernetOn))
            config.EthernetEnabled = ethernetOn;

        string? hdlcTcpEnabled = configuration["XmsgNode:HdlcTcpEnabled"];
        if (!string.IsNullOrEmpty(hdlcTcpEnabled) && bool.TryParse(hdlcTcpEnabled, out bool hdlcTcpOn))
            config.HdlcTcpEnabled = hdlcTcpOn;

        string? hdlcTcpMode = configuration["XmsgNode:HdlcTcpMode"];
        if (!string.IsNullOrEmpty(hdlcTcpMode))
            config.HdlcTcpMode = hdlcTcpMode;

        string? hdlcSerialEnabled = configuration["XmsgNode:HdlcSerialEnabled"];
        if (!string.IsNullOrEmpty(hdlcSerialEnabled) && bool.TryParse(hdlcSerialEnabled, out bool hdlcSerialOn))
            config.HdlcSerialEnabled = hdlcSerialOn;

        string? hdlcHost = configuration["XmsgNode:HdlcHost"];
        if (!string.IsNullOrEmpty(hdlcHost))
            config.HdlcHost = hdlcHost;

        string? hdlcPort = configuration["XmsgNode:HdlcPort"];
        if (!string.IsNullOrEmpty(hdlcPort) && int.TryParse(hdlcPort, out int hdlcPortNumber))
            config.HdlcPort = hdlcPortNumber;

        string? hdlcMaxLines = configuration["XmsgNode:HdlcMaxLines"];
        if (!string.IsNullOrEmpty(hdlcMaxLines) && int.TryParse(hdlcMaxLines, out int hdlcMaxLinesNumber))
            config.HdlcMaxLines = hdlcMaxLinesNumber;

        string? hdlcIdleSeconds = configuration["XmsgNode:HdlcIdleSeconds"];
        if (!string.IsNullOrEmpty(hdlcIdleSeconds) && int.TryParse(hdlcIdleSeconds, out int hdlcIdleSecondsNumber))
            config.HdlcIdleSeconds = hdlcIdleSecondsNumber;

        string? hdlcAnnounce = configuration["XmsgNode:HdlcAnnounceRestart"];
        if (!string.IsNullOrEmpty(hdlcAnnounce) && bool.TryParse(hdlcAnnounce, out bool hdlcAnnounceOn))
            config.HdlcAnnounceRestart = hdlcAnnounceOn;

        string? reachedThrough = configuration["XmsgNode:ReachedThrough"];
        if (reachedThrough != null)
            config.ReachedThrough = reachedThrough;

        string? serialPort = configuration["XmsgNode:SerialPort"];
        if (!string.IsNullOrEmpty(serialPort))
            config.SerialPort = serialPort;

        string? serialSpeed = configuration["XmsgNode:SerialSpeed"];
        if (!string.IsNullOrEmpty(serialSpeed) && int.TryParse(serialSpeed, out int serialSpeedNumber))
            config.SerialSpeed = serialSpeedNumber;

        string? frameLog = configuration["XmsgNode:FrameLogEnabled"];
        if (!string.IsNullOrEmpty(frameLog) && bool.TryParse(frameLog, out bool frameLogOn))
            config.FrameLogEnabled = frameLogOn;

        string? frameLogPath = configuration["XmsgNode:FrameLogPath"];
        if (!string.IsNullOrEmpty(frameLogPath))
            config.FrameLogPath = frameLogPath;

        string? frameLogMax = configuration["XmsgNode:FrameLogMaxBytes"];
        if (!string.IsNullOrEmpty(frameLogMax) && long.TryParse(frameLogMax, out long frameLogMaxNumber))
            config.FrameLogMaxBytes = frameLogMaxNumber;

        string? frameLogFiles = configuration["XmsgNode:FrameLogFiles"];
        if (!string.IsNullOrEmpty(frameLogFiles) && int.TryParse(frameLogFiles, out int frameLogFilesNumber))
            config.FrameLogFiles = frameLogFilesNumber;

        string? bind = configuration["XmsgNode:ProgramBindAddress"];
        if (!string.IsNullOrEmpty(bind))
            config.ProgramBindAddress = bind;

        string? port = configuration["XmsgNode:ProgramPort"];
        if (!string.IsNullOrEmpty(port) && int.TryParse(port, out int portNumber))
            config.ProgramPort = portNumber;

        string? consolePort = configuration["XmsgNode:ConsolePort"];
        if (!string.IsNullOrEmpty(consolePort) && int.TryParse(consolePort, out int consolePortNumber))
            config.ConsolePort = consolePortNumber;

        string? consoleBind = configuration["XmsgNode:ConsoleBindAddress"];
        if (!string.IsNullOrEmpty(consoleBind))
            config.ConsoleBindAddress = consoleBind;

        string? consoleMax = configuration["XmsgNode:ConsoleMaxUsers"];
        if (!string.IsNullOrEmpty(consoleMax) && int.TryParse(consoleMax, out int consoleMaxNumber))
            config.ConsoleMaxUsers = consoleMaxNumber;

        string? logMinimum = configuration["XmsgNode:ProgramLogMinimum"];
        if (!string.IsNullOrEmpty(logMinimum))
            config.ProgramLogMinimum = logMinimum;

        string? token = configuration["XmsgNode:ProgramToken"];
        if (!string.IsNullOrEmpty(token))
            config.ProgramToken = token;

        string? motd = configuration["XmsgNode:Motd"];
        if (!string.IsNullOrEmpty(motd))
            config.Motd = motd;

        string? remoteNames = configuration["XmsgNode:RemoteNames"];
        if (!string.IsNullOrEmpty(remoteNames))
            config.RemoteNames = remoteNames;

        string? hdlcLinks = configuration["XmsgNode:HdlcLinks"];
        if (!string.IsNullOrEmpty(hdlcLinks))
            config.HdlcLinks = hdlcLinks;

        string? hdlcBind = configuration["XmsgNode:HdlcBindAddress"];
        if (!string.IsNullOrEmpty(hdlcBind))
            config.HdlcBindAddress = hdlcBind;

        string? hdlcLoginUser = configuration["XmsgNode:HdlcLoginUser"];
        if (!string.IsNullOrEmpty(hdlcLoginUser))
            config.HdlcLoginUser = hdlcLoginUser;

        string? hdlcLoginPassword = configuration["XmsgNode:HdlcLoginPassword"];
        if (!string.IsNullOrEmpty(hdlcLoginPassword))
            config.HdlcLoginPassword = hdlcLoginPassword;

        string? tlsCertificate = configuration["XmsgNode:TlsCertificatePath"];
        if (!string.IsNullOrEmpty(tlsCertificate))
            config.TlsCertificatePath = tlsCertificate;

        string? tlsPassword = configuration["XmsgNode:TlsCertificatePassword"];
        if (!string.IsNullOrEmpty(tlsPassword))
            config.TlsCertificatePassword = tlsPassword;

        string? programTls = configuration["XmsgNode:ProgramTlsEnabled"];
        if (!string.IsNullOrEmpty(programTls) && bool.TryParse(programTls, out bool programTlsOn))
            config.ProgramTlsEnabled = programTlsOn;

        string? fileServer = configuration["XmsgNode:FileServerEnabled"];
        if (!string.IsNullOrEmpty(fileServer) && bool.TryParse(fileServer, out bool fileServerOn))
            config.FileServerEnabled = fileServerOn;

        string? fileProvider = configuration["XmsgNode:FileServerProvider"];
        if (!string.IsNullOrEmpty(fileProvider))
            config.FileServerProvider = fileProvider;

        string? fileUri = configuration["XmsgNode:FileServerUri"];
        if (!string.IsNullOrEmpty(fileUri))
            config.FileServerUri = fileUri;

        string? fileMount = configuration["XmsgNode:FileServerMountRef"];
        if (!string.IsNullOrEmpty(fileMount))
            config.FileServerMountRef = fileMount;
    }

    private static void ApplyXmsgHubOverrides(IConfiguration configuration, XmsgHubServerConfiguration config)
    {
        string? enabled = configuration["XmsgHub:Enabled"];
        if (!string.IsNullOrEmpty(enabled) && bool.TryParse(enabled, out bool isEnabled))
            config.Enabled = isEnabled;

        string? port = configuration["XmsgHub:Port"];
        if (!string.IsNullOrEmpty(port) && int.TryParse(port, out int portNumber))
            config.Port = portNumber;

        string? bindAddress = configuration["XmsgHub:BindAddress"];
        if (!string.IsNullOrEmpty(bindAddress))
            config.BindAddress = bindAddress;

        string? uplink = configuration["XmsgHub:Uplink"];
        if (!string.IsNullOrEmpty(uplink))
            config.Uplink = uplink;

        string? capture = configuration["XmsgHub:CaptureFile"];
        if (!string.IsNullOrEmpty(capture))
            config.CaptureFile = capture;

        string? frames = configuration["XmsgHub:FrameBufferSize"];
        if (!string.IsNullOrEmpty(frames) && int.TryParse(frames, out int frameCount))
            config.FrameBufferSize = frameCount;

        string? lines = configuration["XmsgHub:LogBufferSize"];
        if (!string.IsNullOrEmpty(lines) && int.TryParse(lines, out int lineCount))
            config.LogBufferSize = lineCount;

        string? interval = configuration["XmsgHub:StatusIntervalSeconds"];
        if (!string.IsNullOrEmpty(interval) && int.TryParse(interval, out int seconds))
            config.StatusIntervalSeconds = seconds;

        // The TLS port and the uplink login (2026-12-12), the same shape as the XMSG node's TLS keys.
        string? uplinkUser = configuration["XmsgHub:UplinkLoginUser"];
        if (!string.IsNullOrEmpty(uplinkUser))
            config.UplinkLoginUser = uplinkUser;

        string? uplinkPassword = configuration["XmsgHub:UplinkLoginPassword"];
        if (!string.IsNullOrEmpty(uplinkPassword))
            config.UplinkLoginPassword = uplinkPassword;

        string? tlsEnabled = configuration["XmsgHub:TlsEnabled"];
        if (!string.IsNullOrEmpty(tlsEnabled) && bool.TryParse(tlsEnabled, out bool tlsOn))
            config.TlsEnabled = tlsOn;

        string? tlsPort = configuration["XmsgHub:TlsPort"];
        if (!string.IsNullOrEmpty(tlsPort) && int.TryParse(tlsPort, out int tlsPortNumber))
            config.TlsPort = tlsPortNumber;

        string? tlsBind = configuration["XmsgHub:TlsBindAddress"];
        if (!string.IsNullOrEmpty(tlsBind))
            config.TlsBindAddress = tlsBind;

        string? tlsCertificate = configuration["XmsgHub:TlsCertificatePath"];
        if (!string.IsNullOrEmpty(tlsCertificate))
            config.TlsCertificatePath = tlsCertificate;

        string? tlsPassword = configuration["XmsgHub:TlsCertificatePassword"];
        if (!string.IsNullOrEmpty(tlsPassword))
            config.TlsCertificatePassword = tlsPassword;
    }

    private static void ApplyDriveWireOverrides(IConfiguration configuration, DriveWireServerConfiguration config)
    {
        string? enabled = configuration["DriveWire:Enabled"];
        if (!string.IsNullOrEmpty(enabled) && bool.TryParse(enabled, out bool isEnabled))
            config.Enabled = isEnabled;

        string? port = configuration["DriveWire:Port"];
        if (!string.IsNullOrEmpty(port) && int.TryParse(port, out int portNumber))
            config.Port = portNumber;

        string? bindAddress = configuration["DriveWire:BindAddress"];
        if (!string.IsNullOrEmpty(bindAddress))
            config.BindAddress = bindAddress;

        string? timeout = configuration["DriveWire:TransactionTimeoutMilliseconds"];
        if (!string.IsNullOrEmpty(timeout) && int.TryParse(timeout, out int timeoutMs))
            config.TransactionTimeoutMilliseconds = timeoutMs;

        // DriveWire:Drives:<drive number>:Path and :ReadOnly. The section children are read with an enumerator, as the
        // configuration API offers no indexed access.
        using IEnumerator<IConfigurationSection> drives = configuration.GetSection("DriveWire:Drives").GetChildren().GetEnumerator();
        while (drives.MoveNext())
        {
            IConfigurationSection section = drives.Current;
            string? path = section["Path"];
            if (string.IsNullOrEmpty(path) || !int.TryParse(section.Key, out int drive))
                continue;

            bool readOnly = bool.TryParse(section["ReadOnly"], out bool ro) && ro;
            config.Drives.RemoveAll(d => d.Drive == drive);
            config.Drives.Add(new DriveWireDriveConfiguration { Drive = drive, Path = path, ReadOnly = readOnly });
        }
    }

    private static void ApplyTnfsOverrides(IConfiguration configuration, TnfsServerConfiguration config)
    {
        // On or off for this run only (--Tnfs:Enabled=false, or Tnfs__Enabled in a container).
        string? enabled = configuration["Tnfs:Enabled"];
        if (!string.IsNullOrEmpty(enabled) && bool.TryParse(enabled, out bool isEnabled))
            config.Enabled = isEnabled;

        string? rootDirOverride = configuration["Tnfs:RootDirectory"];
        if (!string.IsNullOrEmpty(rootDirOverride))
            config.RootDirectory = rootDirOverride;

        string? udpPortOverride = configuration["Tnfs:UdpPort"];
        if (!string.IsNullOrEmpty(udpPortOverride) && int.TryParse(udpPortOverride, out int udpPort))
            config.UdpPort = udpPort;

        string? tcpPortOverride = configuration["Tnfs:TcpPort"];
        if (!string.IsNullOrEmpty(tcpPortOverride) && int.TryParse(tcpPortOverride, out int tcpPort))
            config.TcpPort = tcpPort;

        // UDP and TCP on or off for this run only (--Tnfs:EnableUdp=false, --Tnfs:EnableTcp=false).
        string? enableUdp = configuration["Tnfs:EnableUdp"];
        if (!string.IsNullOrEmpty(enableUdp))
            config.EnableUdp = ParseSwitch(enableUdp, "Tnfs:EnableUdp");

        string? enableTcp = configuration["Tnfs:EnableTcp"];
        if (!string.IsNullOrEmpty(enableTcp))
            config.EnableTcp = ParseSwitch(enableTcp, "Tnfs:EnableTcp");

        // The addresses to listen on for this run only, comma separated
        // (--Tnfs:UdpBindAddresses=127.0.0.1, --Tnfs:TcpBindAddresses=192.168.1.10,::1). An address that cannot
        // be read stops the start, so a typing mistake never leaves the server listening somewhere else.
        string? udpAddresses = configuration["Tnfs:UdpBindAddresses"];
        if (!string.IsNullOrEmpty(udpAddresses))
            config.UdpBindAddresses = ParseAddressList(udpAddresses, "Tnfs:UdpBindAddresses");

        string? tcpAddresses = configuration["Tnfs:TcpBindAddresses"];
        if (!string.IsNullOrEmpty(tcpAddresses))
            config.TcpBindAddresses = ParseAddressList(tcpAddresses, "Tnfs:TcpBindAddresses");

        // Anonymous mounts on or off for this run only (--Tnfs:AllowAnonymous=false).
        string? anonymous = configuration["Tnfs:AllowAnonymous"];
        if (!string.IsNullOrEmpty(anonymous) && bool.TryParse(anonymous, out bool allowAnonymous))
            config.AllowAnonymous = allowAnonymous;

        // The allowed address ranges for this run only, comma separated
        // (--Tnfs:AllowedAddresses=192.168.1.0/24,fd00::/8). A range that cannot be read stops the start,
        // so a typing mistake never leaves the server open to every address.
        string? ranges = configuration["Tnfs:AllowedAddresses"];
        if (!string.IsNullOrEmpty(ranges))
        {
            List<string> list = new List<string>();
            string[] parts = ranges.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (int i = 0; i < parts.Length; i++)
                list.Add(parts[i]);
            string? problem = RetroIO.Identity.AddressRanges.Check(list);
            if (problem != null)
                throw new InvalidOperationException("Tnfs:AllowedAddresses: " + problem);
            config.AllowedAddresses = list;
        }
    }

    // A true/false switch given on the command line; anything else stops the start with the setting named.
    private static bool ParseSwitch(string text, string setting)
    {
        if (bool.TryParse(text, out bool value))
            return value;
        throw new InvalidOperationException($"{setting}: \"{text}\" is not true or false.");
    }

    // A comma separated list of IP addresses; an entry that is not an address stops the start.
    private static List<string> ParseAddressList(string text, string setting)
    {
        string[] parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            throw new InvalidOperationException($"{setting}: give at least one address to listen on, for example 0.0.0.0.");
        List<string> list = new List<string>(parts.Length);
        for (int i = 0; i < parts.Length; i++)
        {
            if (!System.Net.IPAddress.TryParse(parts[i], out _))
                throw new InvalidOperationException($"{setting}: \"{parts[i]}\" is not an IP address. Use an address such as 127.0.0.1, 0.0.0.0 or ::1.");
            list.Add(parts[i]);
        }

        return list;
    }

    private static void ApplyEconetOverrides(IConfiguration configuration, EconetServerConfiguration config)
    {
        // On or off for this run only (--Econet:Enabled=false, or Econet__Enabled in a container).
        string? enabled = configuration["Econet:Enabled"];
        if (!string.IsNullOrEmpty(enabled) && bool.TryParse(enabled, out bool isEnabled))
            config.Enabled = isEnabled;

        string? rootDirOverride = configuration["Econet:RootDirectory"];
        if (!string.IsNullOrEmpty(rootDirOverride))
            config.RootDirectory = rootDirOverride;

        string? udpPortOverride = configuration["Econet:UdpPort"];
        if (!string.IsNullOrEmpty(udpPortOverride) && int.TryParse(udpPortOverride, out int udpPort))
            config.UdpPort = udpPort;

        // Function 0x60, remote management, for this run only (--Econet:RemoteManagement=true).
        string? remoteManagement = configuration["Econet:RemoteManagement"];
        if (!string.IsNullOrEmpty(remoteManagement) && bool.TryParse(remoteManagement, out bool isRemoteManagement))
            config.RemoteManagement = isRemoteManagement;
    }

    /// <summary>
    /// Keeps an old install's protocol on when the default changed to off.
    /// </summary>
    /// <remarks>
    /// TNFS, Econet and DriveWire were on unless their file said otherwise; since 2026-11-23 every
    /// protocol is off until switched on. A file written before it had the <c>Enabled</c> key was
    /// running that protocol, so it keeps running it: the old value, on, is written into the file
    /// on the first start after the update (Ronny's decision, 2026-11-08). A file that has the key
    /// is left as it is.
    /// </remarks>
    /// <typeparam name="T">The settings type.</typeparam>
    /// <param name="json">The file's text.</param>
    /// <param name="configPath">The file.</param>
    /// <param name="config">The settings read from it.</param>
    /// <param name="switchOn">Sets the settings' switch on.</param>
    /// <param name="label">The protocol, for the console line.</param>
    private static void KeepOldSwitch<T>(string json, string configPath, T config, Action<T> switchOn, string label)
    {
        using (JsonDocument document = JsonDocument.Parse(json))
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || document.RootElement.TryGetProperty("Enabled", out _))
            {
                return;
            }
        }

        switchOn(config);
        try
        {
            File.WriteAllText(configPath, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"{label}: the settings file had no on/off switch; it was on before, so \"Enabled\": true was written into {configPath}");
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            Console.WriteLine($"{label}: could not write \"Enabled\": true into {configPath} ({ex.Message}); it stays on for this run");
        }
    }

    /// <summary>
    /// Writes one console line when an econet-config.json still has the retired <c>Dialect</c> key.
    /// </summary>
    /// <remarks>
    /// Until 2026-12-01 the Econet server could answer a few commands as the Pi Econet Bridge file
    /// server did, chosen with <c>Dialect</c>. Ronny decided that day that the server follows Acorn's
    /// Level 3 file server wherever Level 3 has a rule, so the choice is gone. An old file still
    /// loads: the key is ignored (the JSON reader skips names it does not know) and this line says so.
    /// The file is not rewritten.
    /// </remarks>
    /// <param name="json">
    /// The file's text.
    /// </param>
    /// <param name="configPath">
    /// The file.
    /// </param>
    /// <returns>
    /// True when the key was there and the line was written.
    /// </returns>
    public static bool NoteRetiredEconetDialect(string json, string configPath)
    {
        using (JsonDocument document = JsonDocument.Parse(json))
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("Dialect", out _))
            {
                return false;
            }
        }

        Console.WriteLine($"Econet: the \"Dialect\" setting in {configPath} is no longer used and is ignored; the server always answers as Acorn's Level 3 file server, with RetroSrv extensions on top");
        return true;
    }

    private static void SaveConfiguration<T>(string configPath, T config, string label)
    {
        try
        {
            string json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(configPath, json);
            Console.WriteLine($"Created default {label} configuration at: {configPath}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Failed to save default {label} configuration: {ex.Message}");
        }
    }
}
