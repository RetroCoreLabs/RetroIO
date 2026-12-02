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
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RetroIO.Storage.Core.FileSources
{
    /// <summary>
    /// The .xat side file: the properties of a file kept beside it, where the place it is stored
    /// (a host folder, an FTP server) cannot hold them on the file itself.
    /// </summary>
    /// <remarks>
    /// <para><b>The one rule, used everywhere</b></para>
    /// For the file NAME.EXT the side file is NAME.EXT.xat in the same folder. Older copies used
    /// NAME.xat (the extension dropped); that name is still read, never written. A side file that
    /// cannot be read is named NAME.EXT.xat.bad once a server has moved it aside. A listing for
    /// people hides both kinds (<see cref="IsSideFile"/>).
    /// <para><b>The file's form</b></para>
    /// One JSON object, key to value, written indented. A value is written in the form its property
    /// description gives: a number as a JSON number, a yes/no as true or false, anything else as a
    /// string. Reading gives every value back as its text form (a number as its digits, true or
    /// false as <c>true</c> or <c>false</c>), the form an <see cref="IFileSource"/> takes properties in.
    /// This is the same JSON the NDFS side files have always held, so old side files read.
    /// </remarks>
    public static class SideFile
    {
        /// <summary>
        /// The suffix of a side file.
        /// </summary>
        public const string Extension = ".xat";

        /// <summary>
        /// The suffix added to a damaged side file's name when it is moved aside.
        /// </summary>
        public const string DamagedSuffix = ".bad";

        /// <summary>
        /// The suffix added to a side file's name for the new content while it is being written
        /// (NAME.EXT.xat.tmp), before it is renamed over the old side file.
        /// </summary>
        public const string TemporarySuffix = ".tmp";

        /// <summary>
        /// Gives the side file's name for a file: NAME.EXT gives NAME.EXT.xat.
        /// </summary>
        /// <param name="fileName">
        /// The file's name.
        /// </param>
        /// <returns>
        /// The side file's name.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="fileName"/> is empty.
        /// </exception>
        public static string NameFor(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                throw new ArgumentException("A file name is needed.", nameof(fileName));
            }

            return fileName + Extension;
        }

        /// <summary>
        /// Gives the older side file name, with the file's extension dropped: NAME.EXT gives NAME.xat.
        /// </summary>
        /// <param name="fileName">
        /// The file's name.
        /// </param>
        /// <returns>
        /// The older side file name; read, never written.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="fileName"/> is empty.
        /// </exception>
        public static string OldNameFor(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                throw new ArgumentException("A file name is needed.", nameof(fileName));
            }

            int dot = fileName.LastIndexOf('.');
            return (dot > 0 ? fileName.Substring(0, dot) : fileName) + Extension;
        }

        /// <summary>
        /// Tells whether a name is a side file, a damaged one moved aside, or the new content of one
        /// still being written.
        /// </summary>
        /// <param name="name">
        /// A file name.
        /// </param>
        /// <returns>
        /// True for a name ending in .xat, .xat.bad or .xat.tmp, in any case.
        /// </returns>
        public static bool IsSideFile(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }

            return name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(Extension + DamagedSuffix, StringComparison.OrdinalIgnoreCase)
                || IsTemporary(name);
        }

        /// <summary>
        /// Tells whether a name is the new content of a side file while it is being written
        /// (NAME.EXT.xat.tmp). It is renamed over the side file once complete; one is left only when
        /// a program stopped in the middle of a write.
        /// </summary>
        /// <param name="name">
        /// A file name.
        /// </param>
        /// <returns>
        /// True for a name ending in .xat.tmp, in any case.
        /// </returns>
        public static bool IsTemporary(string name)
        {
            return !string.IsNullOrEmpty(name) && name.EndsWith(Extension + TemporarySuffix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Tells whether a name is a damaged side file moved aside (NAME.EXT.xat.bad).
        /// </summary>
        /// <param name="name">
        /// A file name.
        /// </param>
        /// <returns>
        /// True for a name ending in .xat.bad, in any case.
        /// </returns>
        public static bool IsDamaged(string name)
        {
            return !string.IsNullOrEmpty(name) && name.EndsWith(Extension + DamagedSuffix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Gives the name of the file a side file belongs to: NAME.EXT.xat gives NAME.EXT.
        /// </summary>
        /// <param name="sideFileName">
        /// The side file's name.
        /// </param>
        /// <returns>
        /// The file's name, or the name unchanged when it is not a side file.
        /// </returns>
        public static string FileNameOf(string sideFileName)
        {
            if (string.IsNullOrEmpty(sideFileName) || !sideFileName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            {
                return sideFileName;
            }

            return sideFileName.Substring(0, sideFileName.Length - Extension.Length);
        }

        /// <summary>
        /// Writes properties as a side file's text.
        /// </summary>
        /// <param name="properties">
        /// The properties, in their text form.
        /// </param>
        /// <param name="descriptions">
        /// The descriptions that say each value's kind, or null to write every value as a string.
        /// </param>
        /// <returns>
        /// The JSON text.
        /// </returns>
        public static string ToJson(IReadOnlyDictionary<string, string> properties, FileSystemCapabilities? descriptions)
        {
            using MemoryStream buffer = new MemoryStream();
            using (Utf8JsonWriter json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                json.WriteStartObject();
                using IEnumerator<KeyValuePair<string, string>> e = properties.GetEnumerator();
                while (e.MoveNext())
                {
                    OptionKind? kind = descriptions?.Describe(e.Current.Key)?.Kind;
                    string value = e.Current.Value ?? string.Empty;
                    if (kind == OptionKind.Number && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long number))
                    {
                        json.WriteNumber(e.Current.Key, number);
                    }
                    else if (kind == OptionKind.Flag && (value == "true" || value == "false"))
                    {
                        json.WriteBoolean(e.Current.Key, value == "true");
                    }
                    else
                    {
                        json.WriteString(e.Current.Key, value);
                    }
                }

                json.WriteEndObject();
            }

            return Encoding.UTF8.GetString(buffer.ToArray());
        }

        /// <summary>
        /// Reads a side file's text.
        /// </summary>
        /// <param name="json">
        /// The JSON text.
        /// </param>
        /// <returns>
        /// The properties in their text form; a JSON null leaves the key out.
        /// </returns>
        /// <exception cref="FormatException">
        /// Thrown when the text is not one JSON object.
        /// </exception>
        public static Dictionary<string, string> FromJson(string json)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(json ?? string.Empty);
            }
            catch (JsonException e)
            {
                throw new FormatException("A side file must hold one JSON object: " + e.Message, e);
            }

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new FormatException("A side file must hold one JSON object, not " + document.RootElement.ValueKind + ".");
                }

                using JsonElement.ObjectEnumerator members = document.RootElement.EnumerateObject();
                while (members.MoveNext())
                {
                    JsonElement value = members.Current.Value;
                    switch (value.ValueKind)
                    {
                        case JsonValueKind.Null:
                            break;
                        case JsonValueKind.String:
                            result[members.Current.Name] = value.GetString() ?? string.Empty;
                            break;
                        case JsonValueKind.True:
                            result[members.Current.Name] = "true";
                            break;
                        case JsonValueKind.False:
                            result[members.Current.Name] = "false";
                            break;
                        default:
                            // A number keeps the digits it was written with; anything else its JSON text.
                            result[members.Current.Name] = value.GetRawText();
                            break;
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Reads the side file beside a file on a source, the current name first, then the older one.
        /// </summary>
        /// <param name="source">
        /// The source.
        /// </param>
        /// <param name="filePath">
        /// The file's path on the source.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// The properties, or null when there is no side file.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown with <see cref="FileSourceError.InvalidValue"/> when a side file is there but cannot be read.
        /// </exception>
        public static async Task<Dictionary<string, string>?> ReadAsync(IFileSource source, string filePath, CancellationToken cancellationToken = default)
        {
            (string? text, string path) = await ReadTextAndPathAsync(source, filePath, cancellationToken).ConfigureAwait(false);
            if (text == null)
            {
                return null;
            }

            try
            {
                return FromJson(text);
            }
            catch (FormatException e)
            {
                throw new FileSourceException(FileSourceError.InvalidValue, path, "The side file " + path + " cannot be read: " + e.Message, null, e);
            }
        }

        // The side file's text as it stands, or null when there is no side file.
        internal static async Task<string?> ReadTextAsync(IFileSource source, string filePath, CancellationToken cancellationToken)
        {
            (string? text, string _) = await ReadTextAndPathAsync(source, filePath, cancellationToken).ConfigureAwait(false);
            return text;
        }

        // Writes a side file from its whole text.
        internal static Task WriteTextAsync(IFileSource source, string filePath, string text, CancellationToken cancellationToken)
        {
            Split(filePath, out string folder, out string name);
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            return source.WriteAsync(Join(folder, NameFor(name)), new MemoryStream(bytes, writable: false), null, cancellationToken);
        }

        // The current name first, then the older one; the text is null when neither is there.
        private static async Task<(string? Text, string Path)> ReadTextAndPathAsync(IFileSource source, string filePath, CancellationToken cancellationToken)
        {
            Split(filePath, out string folder, out string name);
            string[] names = { NameFor(name), OldNameFor(name) };
            for (int i = 0; i < names.Length; i++)
            {
                string path = Join(folder, names[i]);
                if (i == 1 && names[1] == names[0])
                {
                    break;
                }

                FileMetadata? entry = await source.GetEntryAsync(path, cancellationToken).ConfigureAwait(false);
                if (entry == null || entry.IsDirectory)
                {
                    continue;
                }

                Stream stream = await source.OpenReadAsync(path, cancellationToken).ConfigureAwait(false);
                await using (stream.ConfigureAwait(false))
                {
                    using StreamReader reader = new StreamReader(stream, Encoding.UTF8);
                    return (await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false), path);
                }
            }

            return (null, string.Empty);
        }

        /// <summary>
        /// Writes the side file beside a file on a source, replacing one that is there.
        /// </summary>
        /// <param name="source">
        /// The source.
        /// </param>
        /// <param name="filePath">
        /// The file's path on the source.
        /// </param>
        /// <param name="properties">
        /// The properties, in their text form.
        /// </param>
        /// <param name="descriptions">
        /// The descriptions that say each value's kind (those of the disk the properties came from),
        /// or null.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// A task that ends when the side file is written.
        /// </returns>
        public static Task WriteAsync(IFileSource source, string filePath, IReadOnlyDictionary<string, string> properties, FileSystemCapabilities? descriptions, CancellationToken cancellationToken = default)
        {
            Split(filePath, out string folder, out string name);
            byte[] bytes = Encoding.UTF8.GetBytes(ToJson(properties, descriptions));
            return source.WriteAsync(Join(folder, NameFor(name)), new MemoryStream(bytes, writable: false), null, cancellationToken);
        }

        internal static void Split(string path, out string folder, out string name)
        {
            string p = string.IsNullOrEmpty(path) ? "/" : path.Replace('\\', '/');
            int cut = p.LastIndexOf('/');
            folder = cut <= 0 ? "/" : p.Substring(0, cut);
            name = cut < 0 ? p : p.Substring(cut + 1);
        }

        internal static string Join(string folder, string name) => folder == "/" ? "/" + name : folder + "/" + name;
    }
}
