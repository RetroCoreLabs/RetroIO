//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Management.Contracts;

/// <summary>
/// RetroServer's X.25 switch settings, as kept in x25switch-config.json.
/// </summary>
public class X25SwitchSettingsDto
{
    /// <summary>
    /// Gets or sets whether the switch runs. Saving this starts or stops the switch at once.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Gets or sets the switch's configuration file (ports, routes, users); a relative name is taken from the data
    /// folder.
    /// </summary>
    public string ConfigFile { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the address the telnet management console and the monitoring stream listen on.
    /// </summary>
    public string BindAddress { get; set; } = "127.0.0.1";

    /// <summary>
    /// Gets or sets whether the switch runs now (filled in by the server; ignored when saving).
    /// </summary>
    public bool Running { get; set; }

    /// <summary>
    /// Gets or sets why the switch did not start, or empty (filled in by the server; ignored when saving).
    /// </summary>
    public string FailureReason { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the running switch was started from other settings or another version of its
    /// configuration file, so a restart of the switch is needed to use what is saved (filled in by the server).
    /// </summary>
    public bool RestartRequired { get; set; }
}

/// <summary>
/// The description of the switch configuration file: every section and key the switch reads.
/// </summary>
public class X25ConfigSchemaDto
{
    /// <summary>
    /// Gets or sets the section kinds, in the order an editor shows them.
    /// </summary>
    public List<X25ConfigSectionKindDto> Sections { get; set; } = new();
}

/// <summary>
/// One kind of section in the switch configuration file.
/// </summary>
public class X25ConfigSectionKindDto
{
    /// <summary>
    /// Gets or sets the section name, or for a numbered section the part before the dot (port for [port.3]).
    /// </summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a short label.
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets what the section is for, in plain words.
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets how many numbered sections the switch reads (numbers 0 to one less); 1 for a single section.
    /// </summary>
    public int MaxCount { get; set; }

    /// <summary>
    /// Gets or sets the keys the switch reads in this section.
    /// </summary>
    public List<X25ConfigKeyDto> Keys { get; set; } = new();
}

/// <summary>
/// One key of the switch configuration file.
/// </summary>
public class X25ConfigKeyDto
{
    /// <summary>
    /// Gets or sets the key as written in the file.
    /// </summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a short label.
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets what the key does, in plain words.
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the kind of value: Text, Number, YesNo, Choice, PortRef or List.
    /// </summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the value the switch uses when the key is not in the file, or empty.
    /// </summary>
    public string DefaultValue { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the allowed words for a Choice; empty otherwise.
    /// </summary>
    public List<string> Choices { get; set; } = new();

    /// <summary>
    /// Gets or sets whether the key is a password that is never sent back.
    /// </summary>
    public bool Secret { get; set; }
}

/// <summary>
/// The switch configuration file's sections and values, as read from the file.
/// </summary>
public class X25SwitchConfigDto
{
    /// <summary>
    /// Gets or sets the full path of the file on the server, or empty when no file is set (filled in by the server).
    /// </summary>
    public string FilePath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the file exists yet; a save makes it (filled in by the server).
    /// </summary>
    public bool Exists { get; set; }

    /// <summary>
    /// Gets or sets the sections the switch reads, in file order. When saving, a section left out is removed from
    /// the file.
    /// </summary>
    public List<X25ConfigSectionDto> Sections { get; set; } = new();

    /// <summary>
    /// Gets or sets whether the running switch was started from another version of the file (filled in by the
    /// server).
    /// </summary>
    public bool RestartRequired { get; set; }
}

/// <summary>
/// One section of the switch configuration file, such as [switch] or [port.0].
/// </summary>
public class X25ConfigSectionDto
{
    /// <summary>
    /// Gets or sets the name between the brackets, such as switch or port.0.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the keys set in the section. When saving, a known key left out is removed from the file; a key
    /// the switch does not read stays in the file untouched.
    /// </summary>
    public List<X25ConfigValueDto> Values { get; set; } = new();
}

/// <summary>
/// One key and its value in the switch configuration file.
/// </summary>
public class X25ConfigValueDto
{
    /// <summary>
    /// Gets or sets the key.
    /// </summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the value. For a secret key the server always sends null; when saving, null keeps the stored
    /// value and any other text replaces it.
    /// </summary>
    public string? Value { get; set; }

    /// <summary>
    /// Gets or sets whether a secret key has a value in the file (filled in by the server).
    /// </summary>
    public bool SecretSet { get; set; }
}

/// <summary>
/// What the running X.25 switch is doing now.
/// </summary>
public class X25SwitchLiveDto
{
    /// <summary>
    /// Gets or sets whether the switch runs now; everything else is empty when it does not.
    /// </summary>
    public bool Running { get; set; }

    /// <summary>
    /// Gets or sets the switch's name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the switch's DNIC.
    /// </summary>
    public string Dnic { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets how long the switch has run, in seconds.
    /// </summary>
    public long UptimeSeconds { get; set; }

    /// <summary>
    /// Gets or sets the telnet management console's TCP port, or 0 when it is not open.
    /// </summary>
    public int ManagementConsolePort { get; set; }

    /// <summary>
    /// Gets or sets the monitoring stream's TCP port, or 0 when it is off.
    /// </summary>
    public int MonitorPort { get; set; }

    /// <summary>
    /// Gets or sets the ports and their counters.
    /// </summary>
    public List<X25PortLiveDto> Ports { get; set; } = new();

    /// <summary>
    /// Gets or sets the calls and permanent circuits that are up now.
    /// </summary>
    public List<X25CallLiveDto> Calls { get; set; } = new();

    /// <summary>
    /// Gets or sets the switch's log lines after the one asked for, oldest first.
    /// </summary>
    public List<X25LogLineDto> Log { get; set; } = new();
}

/// <summary>
/// One port of the running switch.
/// </summary>
public class X25PortLiveDto
{
    /// <summary>
    /// Gets or sets the port's number.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the port's name, or empty.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets access or trunk.
    /// </summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets how the line is carried (xot, hdlc-tcp, hdlc-ppp, hdlc-serial).
    /// </summary>
    public string Transport { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets dce or dte.
    /// </summary>
    public string Mode { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the port runs.
    /// </summary>
    public bool Active { get; set; }

    /// <summary>
    /// Gets or sets whether the far end is connected now.
    /// </summary>
    public bool PeerConnected { get; set; }

    /// <summary>
    /// Gets or sets the calls that arrived on the port.
    /// </summary>
    public long CallsIn { get; set; }

    /// <summary>
    /// Gets or sets the calls sent out of the port.
    /// </summary>
    public long CallsOut { get; set; }

    /// <summary>
    /// Gets or sets the calls cleared on the port.
    /// </summary>
    public long CallsCleared { get; set; }

    /// <summary>
    /// Gets or sets the data packets received.
    /// </summary>
    public long PacketsIn { get; set; }

    /// <summary>
    /// Gets or sets the data packets sent.
    /// </summary>
    public long PacketsOut { get; set; }

    /// <summary>
    /// Gets or sets the data bytes received.
    /// </summary>
    public long BytesIn { get; set; }

    /// <summary>
    /// Gets or sets the data bytes sent.
    /// </summary>
    public long BytesOut { get; set; }
}

/// <summary>
/// One call (or permanent circuit) through the running switch.
/// </summary>
public class X25CallLiveDto
{
    /// <summary>
    /// Gets or sets the port the call came in on.
    /// </summary>
    public int InPort { get; set; }

    /// <summary>
    /// Gets or sets the channel on the incoming port.
    /// </summary>
    public int InChannel { get; set; }

    /// <summary>
    /// Gets or sets the port the call goes out on.
    /// </summary>
    public int OutPort { get; set; }

    /// <summary>
    /// Gets or sets the channel on the outgoing port.
    /// </summary>
    public int OutChannel { get; set; }

    /// <summary>
    /// Gets or sets the caller's address.
    /// </summary>
    public string Calling { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the called address.
    /// </summary>
    public string Called { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the far end has accepted the call.
    /// </summary>
    public bool Connected { get; set; }

    /// <summary>
    /// Gets or sets how long the call has been up, in seconds.
    /// </summary>
    public long Seconds { get; set; }

    /// <summary>
    /// Gets or sets the data bytes sent from caller to called.
    /// </summary>
    public long BytesForward { get; set; }

    /// <summary>
    /// Gets or sets the data bytes sent from called to caller.
    /// </summary>
    public long BytesReverse { get; set; }
}

/// <summary>
/// One log line of the running switch.
/// </summary>
public class X25LogLineDto
{
    /// <summary>
    /// Gets or sets the line's number; ask for lines after it to get only new ones.
    /// </summary>
    public long Seq { get; set; }

    /// <summary>
    /// Gets or sets when the line was written (UTC).
    /// </summary>
    public DateTime Time { get; set; }

    /// <summary>
    /// Gets or sets the level: Trace, Debug, Information, Warning, Error or Critical.
    /// </summary>
    public string Level { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the text.
    /// </summary>
    public string Message { get; set; } = string.Empty;
}
