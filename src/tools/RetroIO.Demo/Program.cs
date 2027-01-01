//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Formats;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Ndfs.Drivers;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Demo
{
    /// <summary>
    /// A console walk through the RetroIO file sources: open anything with files in it, browse it,
    /// read a file or a raw block, and copy files out and in with their properties.
    /// </summary>
    /// <remarks>
    /// <para><b>Nothing is named here</b></para>
    /// The list of things to open is the registry of source kinds, and each kind's questions are its
    /// own setting descriptions; the formats are the driver factory's. A new kind or driver shows up
    /// here without a change to this program.
    /// </remarks>
    internal static class Program
    {
        private static readonly List<IFileSource> s_open = new List<IFileSource>();
        private static readonly List<string> s_openNames = new List<string>();
        private static FileSourceKindRegistry s_kinds = null!;
        private static DriverFactory s_drivers = null!;

        private static void Main()
        {
            s_drivers = new DriverFactory();
            s_drivers.Register(new CommodoreDiskDriverProvider());
            s_drivers.Register(new G64DriverProvider());
            s_drivers.Register(new T64DriverProvider());
            s_drivers.Register(new S5DriverProvider());
            s_drivers.Register(new CpioDriverProvider());
            s_drivers.Register(new LhaDriverProvider());
            s_drivers.Register(new LzxDriverProvider());
            s_drivers.Register(new DmsDriverProvider());
            s_drivers.Register(new ZipDriverProvider());
            s_drivers.Register(new AmigaUnixBootDriverProvider());
            s_drivers.Register(new AmigaUnixTapeDriverProvider());
            s_drivers.Register(new PcFloppyDriverProvider());
            s_drivers.Register(new AtariFloppyDriverProvider());
            s_drivers.Register(new AtariMsaDriverProvider());
            s_drivers.Register(new AtariStxDriverProvider());
            s_drivers.Register(new AtariHardDiskDriverProvider());
            s_drivers.Register(new DragonVdkDriverProvider());
            s_drivers.Register(new DragonDskDriverProvider());
            s_drivers.Register(new DragonDmkDriverProvider());
            s_drivers.Register(new NdfsDriverProvider());
            s_drivers.Register(new V7DriverProvider());
            s_drivers.Register(new FfsDriverProvider());
            s_drivers.Register(new CpmDriverProvider());

            s_kinds = new FileSourceKindRegistry();
            s_kinds.Add(new DiskImageFileSourceKind(s_drivers));
            FileSourceKinds.AddTo(s_kinds);
            RetroIO.Storage.Azure.AzureBlobFileSourceKind.AddTo(s_kinds);

            Console.WriteLine("RetroIO demo - open anything with files in it.");
            try
            {
                while (true)
                {
                    Console.WriteLine();
                    Console.WriteLine("1. Open a source       2. List open sources   3. Browse a source");
                    Console.WriteLine("4. Close a source      5. Formats the drivers know");
                    Console.WriteLine("0. Exit");
                    string choice = Ask("Choice");
                    if (choice == "0")
                    {
                        return;
                    }

                    try
                    {
                        switch (choice)
                        {
                            case "1": OpenSource(); break;
                            case "2": ListOpen(); break;
                            case "3": Browse(); break;
                            case "4": CloseSource(); break;
                            case "5": ListFormats(); break;
                            default: Console.WriteLine("No such choice."); break;
                        }
                    }
                    catch (FileSourceException e)
                    {
                        Console.WriteLine("Refused (" + e.Error + "): " + e.Message);
                    }
                }
            }
            finally
            {
                for (int i = 0; i < s_open.Count; i++)
                {
                    s_open[i].Dispose();
                }
            }
        }

        private static void OpenSource()
        {
            IReadOnlyList<IFileSourceKind> kinds = s_kinds.Kinds;
            for (int i = 0; i < kinds.Count; i++)
            {
                Console.WriteLine((i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(3) + ". " + kinds[i].Name + " - " + kinds[i].Description);
            }

            int pick = AskNumber("Kind", 1, kinds.Count) - 1;
            IFileSourceKind kind = kinds[pick];
            Dictionary<string, string> settings = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < kind.ConnectionOptions.Count; i++)
            {
                OptionDescription option = kind.ConnectionOptions[i];
                string value = AskSetting(option);
                if (value.Length != 0)
                {
                    settings[option.Id] = value;
                }
            }

            IFileSource source = kind.OpenAsync(settings).GetAwaiter().GetResult();
            s_open.Add(source);
            s_openNames.Add(kind.Name);
            FileSourceDescription d = source.Describe();
            Console.WriteLine("Opened " + d.Name + " (" + d.Kind + (d.IsReadOnly ? ", read-only" : string.Empty) + ").");
        }

        private static void ListOpen()
        {
            if (s_open.Count == 0)
            {
                Console.WriteLine("Nothing is open.");
                return;
            }

            for (int i = 0; i < s_open.Count; i++)
            {
                FileSourceDescription d = s_open[i].Describe();
                string space = d.TotalBytes.HasValue ? "  " + Bytes(d.FreeBytes ?? 0) + " free of " + Bytes(d.TotalBytes.Value) : string.Empty;
                Console.WriteLine((i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(3) + ". " + d.Name + " [" + s_openNames[i] + "]" + (d.IsReadOnly ? " read-only" : string.Empty) + space);
            }
        }

        private static void CloseSource()
        {
            IFileSource? source = PickOpen();
            if (source != null)
            {
                int at = s_open.IndexOf(source);
                source.Dispose();
                s_open.RemoveAt(at);
                s_openNames.RemoveAt(at);
                Console.WriteLine("Closed.");
            }
        }

        private static void ListFormats()
        {
            string[] types = s_drivers.GetRegisteredTypes();
            for (int i = 0; i < types.Length; i++)
            {
                IFileSystemDriverProvider? provider = s_drivers.GetProvider(types[i]);
                Console.WriteLine(types[i].PadRight(12) + (provider == null ? string.Empty : provider.Description));
            }
        }

        private static void Browse()
        {
            IFileSource? source = PickOpen();
            if (source == null)
            {
                return;
            }

            string folder = "/";
            Console.WriteLine("Commands: ls, cd NAME, cd .., cat NAME, hex NAME, props NAME, get NAME HOSTFOLDER,");
            Console.WriteLine("          put HOSTFILE, mkdir NAME, rm NAME, block N or block T S, q");
            while (true)
            {
                string line = Ask(folder);
                int space = line.IndexOf(' ');
                string command = space < 0 ? line : line.Substring(0, space);
                string rest = space < 0 ? string.Empty : line.Substring(space + 1).Trim();
                try
                {
                    switch (command)
                    {
                        case "q":
                            return;
                        case "ls":
                            List(source, folder);
                            break;
                        case "cd":
                            folder = rest == ".." ? Parent(folder) : Folder(source, Join(folder, rest));
                            break;
                        case "cat":
                            Console.WriteLine(Encoding.ASCII.GetString(Read(source, Join(folder, rest))));
                            break;
                        case "hex":
                            Hex(Read(source, Join(folder, rest)));
                            break;
                        case "props":
                            Properties(source, Join(folder, rest));
                            break;
                        case "get":
                            CopyOut(source, folder, rest);
                            break;
                        case "put":
                            CopyIn(source, folder, rest);
                            break;
                        case "mkdir":
                            source.CreateFolderAsync(Join(folder, rest)).GetAwaiter().GetResult();
                            break;
                        case "rm":
                            source.DeleteAsync(Join(folder, rest)).GetAwaiter().GetResult();
                            break;
                        case "block":
                            Block(source, rest);
                            break;
                        default:
                            Console.WriteLine("No such command.");
                            break;
                    }
                }
                catch (FileSourceException e)
                {
                    Console.WriteLine("Refused (" + e.Error + "): " + e.Message);
                }
            }
        }

        private static void List(IFileSource source, string folder)
        {
            IReadOnlyList<FileMetadata> entries = source.ListAsync(folder).GetAwaiter().GetResult();
            for (int i = 0; i < entries.Count; i++)
            {
                FileMetadata e = entries[i];
                string when = e.ModifiedTime.HasValue ? e.ModifiedTime.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : string.Empty;
                Console.WriteLine((e.IsDirectory ? "<folder>" : e.Size.ToString(CultureInfo.InvariantCulture)).PadLeft(10) + "  " + when.PadRight(16) + "  " + e.Name);
            }

            Console.WriteLine(entries.Count + " entries.");
        }

        private static string Folder(IFileSource source, string path)
        {
            FileMetadata? entry = source.GetEntryAsync(path).GetAwaiter().GetResult();
            if (entry == null || !entry.IsDirectory)
            {
                throw new FileSourceException(FileSourceError.NotFound, path, "There is no folder " + path + ".");
            }

            return path;
        }

        private static void Properties(IFileSource source, string path)
        {
            // The labels come from the source's own descriptions of its properties.
            FileSystemCapabilities described = source.Describe().Properties;
            IReadOnlyDictionary<string, string> values = source.GetPropertiesAsync(path).GetAwaiter().GetResult();
            using IEnumerator<KeyValuePair<string, string>> e = values.GetEnumerator();
            while (e.MoveNext())
            {
                OptionDescription? d = described.Describe(e.Current.Key);
                Console.WriteLine((d == null ? e.Current.Key : d.Label).PadRight(24) + e.Current.Value);
            }

            if (values.Count == 0)
            {
                Console.WriteLine("This source holds no properties for it.");
            }
        }

        private static void CopyOut(IFileSource source, string folder, string rest)
        {
            int cut = rest.IndexOf(' ');
            if (cut < 0)
            {
                Console.WriteLine("Give the name and the host folder: get NAME HOSTFOLDER");
                return;
            }

            string name = rest.Substring(0, cut);
            using LocalFolderFileSource host = new LocalFolderFileSource(rest.Substring(cut + 1).Trim(), false);
            FileCopyResult result = FileCopy.CopyWithPropertiesAsync(source, Join(folder, name), host, "/" + name).GetAwaiter().GetResult();
            Console.WriteLine("Copied." + (result.SideFilePath.Length == 0 ? string.Empty : " Properties kept in " + result.SideFilePath + "."));
        }

        private static void CopyIn(IFileSource source, string folder, string hostFile)
        {
            string full = Path.GetFullPath(hostFile);
            using LocalFolderFileSource host = new LocalFolderFileSource(Path.GetDirectoryName(full)!, true);
            string name = Path.GetFileName(full);
            FileCopyResult result = FileCopy.CopyWithPropertiesAsync(host, "/" + name, source, Join(folder, name)).GetAwaiter().GetResult();
            Console.WriteLine("Copied." + (result.NotCarried.Count == 0 ? string.Empty : " Not carried: " + string.Join(", ", result.NotCarried) + "."));
        }

        private static void Block(IFileSource source, string number)
        {
            // Raw blocks are a disk image's own; other sources have none.
            if (source is not DriverFileSource disk || !disk.Driver.HasBlockAccess)
            {
                Console.WriteLine("This source has no raw blocks.");
                return;
            }

            // One number is a linear block; two are a track and a sector, as Commodore disks count.
            string[] parts = number.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            BlockAddress address;
            if (parts.Length == 1 && uint.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out uint lba))
            {
                address = BlockAddress.FromLBA(lba);
            }
            else if (parts.Length == 2 && byte.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out byte track)
                && byte.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out byte sector))
            {
                address = BlockAddress.FromTrackSector(track, sector);
            }
            else
            {
                Console.WriteLine("Give a block number, or a track and a sector: block N, block T S");
                return;
            }

            byte[] buffer = new byte[4096];
            int read = disk.Driver.ReadBlock(address, buffer);
            Hex(buffer.AsSpan(0, read).ToArray());
        }

        private static byte[] Read(IFileSource source, string path)
        {
            using Stream s = source.OpenReadAsync(path).GetAwaiter().GetResult();
            using MemoryStream copy = new MemoryStream();
            s.CopyTo(copy);
            return copy.ToArray();
        }

        private static void Hex(byte[] data)
        {
            for (int i = 0; i < data.Length; i += 16)
            {
                StringBuilder line = new StringBuilder(i.ToString("X6", CultureInfo.InvariantCulture) + "  ");
                StringBuilder text = new StringBuilder();
                for (int j = 0; j < 16; j++)
                {
                    if (i + j < data.Length)
                    {
                        byte b = data[i + j];
                        line.Append(b.ToString("X2", CultureInfo.InvariantCulture)).Append(' ');
                        text.Append(b >= 32 && b <= 126 ? (char)b : '.');
                    }
                    else
                    {
                        line.Append("   ");
                    }
                }

                Console.WriteLine(line.Append(' ').Append(text).ToString());
            }
        }

        private static IFileSource? PickOpen()
        {
            if (s_open.Count == 0)
            {
                Console.WriteLine("Nothing is open.");
                return null;
            }

            ListOpen();
            return s_open[AskNumber("Source", 1, s_open.Count) - 1];
        }

        private static string AskSetting(OptionDescription option)
        {
            Console.WriteLine(option.Label + ": " + option.Description);
            if (option.Kind == OptionKind.Choice)
            {
                for (int i = 0; i < option.Choices.Count; i++)
                {
                    string label = i < option.ChoiceLabels.Count ? option.ChoiceLabels[i] : option.Choices[i];
                    Console.WriteLine("    " + (label.Length == 0 ? "(empty)" : label));
                }
            }

            string shown = option.Secret || option.Default.Length == 0 ? string.Empty : " [" + option.Default + "]";
            string answer = option.Secret ? AskHidden(option.Label) : Ask(option.Label + shown);
            return answer;
        }

        private static string Ask(string prompt)
        {
            Console.Write(prompt + "> ");
            return (Console.ReadLine() ?? string.Empty).Trim();
        }

        private static string AskHidden(string prompt)
        {
            Console.Write(prompt + " (not shown)> ");
            StringBuilder typed = new StringBuilder();
            while (true)
            {
                ConsoleKeyInfo key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter)
                {
                    Console.WriteLine();
                    return typed.ToString();
                }

                if (key.Key == ConsoleKey.Backspace)
                {
                    if (typed.Length > 0)
                    {
                        typed.Length--;
                    }
                }
                else
                {
                    typed.Append(key.KeyChar);
                }
            }
        }

        private static int AskNumber(string prompt, int low, int high)
        {
            while (true)
            {
                if (int.TryParse(Ask(prompt + " " + low + "-" + high), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= low && n <= high)
                {
                    return n;
                }

                Console.WriteLine("Give a number from " + low + " to " + high + ".");
            }
        }

        private static string Join(string folder, string name)
        {
            if (name.StartsWith('/'))
            {
                return name;
            }

            return folder == "/" ? "/" + name : folder + "/" + name;
        }

        private static string Parent(string folder)
        {
            int cut = folder.LastIndexOf('/');
            return cut <= 0 ? "/" : folder.Substring(0, cut);
        }

        private static string Bytes(long n) => n >= 1024 * 1024 ? (n / (1024.0 * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " MB" : (n / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
    }
}
