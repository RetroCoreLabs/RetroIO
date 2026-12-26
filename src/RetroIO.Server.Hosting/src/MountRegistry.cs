//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Extensions.DependencyInjection;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Core;

namespace RetroIO.Server.Hosting;

/// <summary>
/// Something a running server made from a <c>mounts.json</c> volume: an Econet disc or the COSMOS file server's own
/// store. It is told when the volume's storage changes, so it serves the new storage at once.
/// </summary>
public interface IMountUser
{
    /// <summary>
    /// Adds a plain description of every running thing made from a volume, such as "Econet disc 0 (Games)".
    /// </summary>
    /// <param name="volumeId">
    /// The volume id.
    /// </param>
    /// <param name="into">
    /// Receives the descriptions; nothing is added when this user serves nothing from the volume.
    /// </param>
    void ServedFrom(string volumeId, List<string> into);

    /// <summary>
    /// Opens the volume's new storage for everything this user made from it, without using it yet.
    /// </summary>
    /// <param name="entry">
    /// The volume as it is to be saved.
    /// </param>
    /// <param name="problem">
    /// Receives why the new storage cannot be used, in plain words, or null.
    /// </param>
    /// <returns>
    /// The change ready to be made, or null when this user serves nothing from the volume or a problem was found.
    /// </returns>
    IMountChange? Prepare(UnifiedMountEntry entry, out string? problem);
}

/// <summary>
/// A change of storage made ready by <see cref="IMountUser.Prepare"/>: either made, or given up, never both.
/// </summary>
public interface IMountChange
{
    /// <summary>
    /// Serves the new storage from now on, and closes the old one.
    /// </summary>
    void Commit();

    /// <summary>
    /// Closes the new storage again; the old one stays in use.
    /// </summary>
    void Abandon();
}

/// <summary>
/// The one list of mounted volumes (<c>mounts.json</c> in the data folder) while RetroServer runs: the management API
/// saves through it, and every running server made from a volume is told at once (Ronny, 2026-12-26: changes take
/// effect at once, with no restart).
/// </summary>
/// <remarks>
/// <para>
/// Before 2026-12-26 the list was read once, when RetroServer started. A volume an Econet disc or the COSMOS file server
/// was made from kept its old storage until a restart, and a volume removed while a disc used it stopped the Econet
/// server from starting next time.
/// </para>
/// <para>
/// The rules of a save:
/// </para>
/// <list type="bullet">
/// <item><description>A volume that a module's settings name (an Econet disc, the COSMOS file server) cannot be removed
/// or renamed: the save is refused with the names of those modules.</description></item>
/// <item><description>A volume whose storage changes (kind, address, read-only, file system, user, password) is opened
/// anew for every running thing made from it before anything is saved. When one of them cannot use it, nothing is
/// saved and nothing changes.</description></item>
/// <item><description>Otherwise the file is written, and then every running thing switches to the new storage.
/// </description></item>
/// </list>
/// </remarks>
public sealed class MountRegistry
{
    private readonly object _gate = new object();
    private readonly List<IMountUser> _users = new List<IMountUser>();

    /// <summary>
    /// Creates the list over one <c>mounts.json</c> file.
    /// </summary>
    /// <param name="path">
    /// The file; its folder is the data folder, where the module settings files are read from too.
    /// </param>
    public MountRegistry(string path)
    {
        Path = path ?? throw new ArgumentNullException(nameof(path));
    }

    /// <summary>
    /// Gets the <c>mounts.json</c> file.
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// Gets the data folder the file is in.
    /// </summary>
    public string DataFolder
    {
        get { return System.IO.Path.GetDirectoryName(Path) ?? string.Empty; }
    }

    /// <summary>
    /// Gets the registry already added to the services, or adds one over the given file now. One object for the whole
    /// host, so the management API saves through the one the servers were told about.
    /// </summary>
    /// <param name="services">
    /// The host's services.
    /// </param>
    /// <param name="path">
    /// The <c>mounts.json</c> file, used only when no registry was added yet.
    /// </param>
    /// <returns>
    /// The registry.
    /// </returns>
    public static MountRegistry Registered(IServiceCollection services, string path)
    {
        for (int i = 0; i < services.Count; i++)
        {
            if (services[i].ServiceType == typeof(MountRegistry) && services[i].ImplementationInstance is MountRegistry found)
            {
                return found;
            }
        }

        MountRegistry made = new MountRegistry(path);
        services.AddSingleton(made);
        return made;
    }

    /// <summary>
    /// Adds a running server made from volumes, to be told of changes.
    /// </summary>
    /// <param name="user">
    /// The server's part made from volumes.
    /// </param>
    public void AddUser(IMountUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (_gate)
        {
            _users.Add(user);
        }
    }

    /// <summary>
    /// Takes a server's part made from volumes off the list, when that server stops; it is told of no more changes.
    /// </summary>
    /// <param name="user">
    /// The part given to <see cref="AddUser"/>.
    /// </param>
    /// <returns>
    /// True when it was on the list.
    /// </returns>
    public bool RemoveUser(IMountUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (_gate)
        {
            return _users.Remove(user);
        }
    }

    /// <summary>
    /// Reads the list as it is saved now.
    /// </summary>
    /// <returns>
    /// The list; empty when there is no file.
    /// </returns>
    public UnifiedMountConfig Load()
    {
        lock (_gate)
        {
            return File.Exists(Path) ? UnifiedMountConfigStore.Load(Path) : new UnifiedMountConfig();
        }
    }

    /// <summary>
    /// Lists every module whose saved settings name a volume, in plain words, whether or not the module runs now.
    /// </summary>
    /// <param name="volumeId">
    /// The volume id.
    /// </param>
    /// <returns>
    /// Descriptions such as "Econet disc 0 (Games)" and "COSMOS file server"; empty when nothing names it.
    /// </returns>
    public List<string> NamedBy(string volumeId)
    {
        List<string> result = new List<string>();
        string data = DataFolder;

        EconetServerConfiguration econet = ProtocolConfigurationLoader.ReadSettingsFile(
            data, ProtocolConfigurationLoader.EconetConfigurationFileName, EconetServerConfiguration.GetDefault);
        List<EconetDiscConfiguration>? discs = econet.Discs;
        if (discs != null)
        {
            for (int i = 0; i < discs.Count; i++)
            {
                if (string.Equals(discs[i].MountRef, volumeId, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(EconetDiscName(discs[i]));
                }
            }
        }

        XmsgNodeServerConfiguration node = ProtocolConfigurationLoader.ReadSettingsFile(
            data, ProtocolConfigurationLoader.XmsgNodeConfigurationFileName, XmsgNodeServerConfiguration.GetDefault);
        if (string.Equals(node.FileServerMountRef, volumeId, StringComparison.OrdinalIgnoreCase))
        {
            result.Add(CosmosFileServerName);
        }

        return result;
    }

    /// <summary>
    /// The words a COSMOS file server made from a volume is named with.
    /// </summary>
    public const string CosmosFileServerName = "COSMOS file server";

    /// <summary>
    /// Names an Econet disc in plain words.
    /// </summary>
    /// <param name="disc">
    /// The disc's settings.
    /// </param>
    /// <returns>
    /// For example "Econet disc 0 (Games)".
    /// </returns>
    public static string EconetDiscName(EconetDiscConfiguration disc)
    {
        ArgumentNullException.ThrowIfNull(disc);
        return "Econet disc " + disc.Index.ToString(System.Globalization.CultureInfo.InvariantCulture) + " (" + disc.AcornName + ")";
    }

    /// <summary>
    /// Lists everything running that serves a volume now, in plain words.
    /// </summary>
    /// <param name="volumeId">
    /// The volume id.
    /// </param>
    /// <returns>
    /// The descriptions; empty when nothing running serves it.
    /// </returns>
    public List<string> ServedNow(string volumeId)
    {
        List<string> result = new List<string>();
        IMountUser[] users;
        lock (_gate)
        {
            users = _users.ToArray();
        }

        for (int i = 0; i < users.Length; i++)
        {
            users[i].ServedFrom(volumeId, result);
        }

        return result;
    }

    /// <summary>
    /// Saves a new list and makes every running server use it at once, or refuses it and changes nothing.
    /// </summary>
    /// <param name="next">
    /// The whole new list.
    /// </param>
    /// <returns>
    /// Null when saved; otherwise why it was refused, in plain words.
    /// </returns>
    public string? Save(UnifiedMountConfig next)
    {
        ArgumentNullException.ThrowIfNull(next);
        lock (_gate)
        {
            UnifiedMountConfig stored = File.Exists(Path) ? UnifiedMountConfigStore.Load(Path) : new UnifiedMountConfig();

            // A volume taken out (or renamed, which takes the old id out) while something is made from it is refused:
            // the thing made from it would lose its storage, and its settings would stop it from starting next time.
            for (int i = 0; i < stored.Mounts.Count; i++)
            {
                string id = stored.Mounts[i].VolumeId;
                if (Find(next, id) != null)
                {
                    continue;
                }

                List<string> users = NamedBy(id);
                List<string> serving = ServedNowLocked(id);
                for (int s = 0; s < serving.Count; s++)
                {
                    if (!users.Contains(serving[s]))
                    {
                        users.Add(serving[s]);
                    }
                }

                if (users.Count > 0)
                {
                    return "The volume '" + id + "' cannot be removed: " + string.Join(" and ", users)
                        + (users.Count == 1 ? " uses it" : " use it")
                        + ". Point " + (users.Count == 1 ? "it" : "them") + " at other storage first, then remove the volume.";
                }
            }

            // Every volume whose storage changes is opened anew for everything running that was made from it, before
            // anything is saved. One that cannot be used gives up all of them and changes nothing.
            List<IMountChange> changes = new List<IMountChange>();
            for (int i = 0; i < next.Mounts.Count; i++)
            {
                UnifiedMountEntry entry = next.Mounts[i];
                UnifiedMountEntry? before = Find(stored, entry.VolumeId);
                if (before == null || SameStorage(before, entry))
                {
                    continue;
                }

                for (int u = 0; u < _users.Count; u++)
                {
                    IMountChange? change = _users[u].Prepare(entry, out string? problem);
                    if (problem != null)
                    {
                        for (int c = 0; c < changes.Count; c++)
                        {
                            changes[c].Abandon();
                        }

                        return "The volume '" + entry.VolumeId + "' was not changed: " + problem;
                    }

                    if (change != null)
                    {
                        changes.Add(change);
                    }
                }
            }

            try
            {
                UnifiedMountConfigStore.Save(next, Path);
            }
            catch
            {
                for (int c = 0; c < changes.Count; c++)
                {
                    changes[c].Abandon();
                }

                throw;
            }

            for (int c = 0; c < changes.Count; c++)
            {
                changes[c].Commit();
            }

            return null;
        }
    }

    /// <summary>
    /// Tells whether two entries of the same volume point at the same storage in the same way.
    /// </summary>
    /// <param name="a">
    /// One entry.
    /// </param>
    /// <param name="b">
    /// The other.
    /// </param>
    /// <returns>
    /// True when nothing that decides the storage differs.
    /// </returns>
    public static bool SameStorage(UnifiedMountEntry a, UnifiedMountEntry b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return string.Equals(a.ProviderType, b.ProviderType, StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.SourceUri, b.SourceUri, StringComparison.Ordinal)
            && a.IsReadOnly == b.IsReadOnly
            && string.Equals(a.FileSystemType ?? string.Empty, b.FileSystemType ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.Username ?? string.Empty, b.Username ?? string.Empty, StringComparison.Ordinal)
            && string.Equals(a.Password ?? string.Empty, b.Password ?? string.Empty, StringComparison.Ordinal);
    }

    private List<string> ServedNowLocked(string volumeId)
    {
        List<string> result = new List<string>();
        for (int i = 0; i < _users.Count; i++)
        {
            _users[i].ServedFrom(volumeId, result);
        }

        return result;
    }

    private static UnifiedMountEntry? Find(UnifiedMountConfig config, string volumeId)
    {
        for (int i = 0; i < config.Mounts.Count; i++)
        {
            if (string.Equals(config.Mounts[i].VolumeId, volumeId, StringComparison.OrdinalIgnoreCase))
            {
                return config.Mounts[i];
            }
        }

        return null;
    }
}
