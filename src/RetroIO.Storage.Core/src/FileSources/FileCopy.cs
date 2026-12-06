//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace RetroIO.Storage.Core.FileSources
{
    /// <summary>
    /// What a copy with properties did with them.
    /// </summary>
    public sealed class FileCopyResult
    {
        /// <summary>
        /// Gets the properties that reached the copy, set on the file or kept in its side file.
        /// </summary>
        public IReadOnlyList<string> Carried { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Gets the properties the target could not take: it has no such property, or the disk
        /// decides it and it cannot be changed (for example a date the disk sets on writing).
        /// </summary>
        public IReadOnlyList<string> NotCarried { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Gets the path of the side file written beside the copy, or empty when none was.
        /// </summary>
        public string SideFilePath { get; init; } = string.Empty;

        /// <summary>
        /// Gets whether bit 7 (even parity) was taken off every byte of the copy, on the way out
        /// of a source with a <see cref="FileSystemCapabilities.TextParityKey"/>.
        /// </summary>
        public bool ParityStripped { get; init; }

        /// <summary>
        /// Gets whether bit 7 (even parity) was put back on every byte of the copy, on the way
        /// into a source with a <see cref="FileSystemCapabilities.TextParityKey"/>.
        /// </summary>
        public bool ParityAdded { get; init; }

        /// <summary>
        /// Gets what the copy has to say about the parity, for the person who asked: for example
        /// that a file was not stripped because not every byte has even parity. Empty when there is
        /// nothing to say.
        /// </summary>
        public string ParityNote { get; init; } = string.Empty;
    }

    /// <summary>
    /// Choices for a copy with properties.
    /// </summary>
    public sealed class FileCopyOptions
    {
        /// <summary>
        /// Gets the options of a plain copy: nothing changed in the bytes.
        /// </summary>
        public static FileCopyOptions Default { get; } = new FileCopyOptions();

        /// <summary>
        /// Gets whether a copy off a source with a <see cref="FileSystemCapabilities.TextParityKey"/>
        /// (an NDFS disk image) into a place that keeps a side file takes the even-parity bit 7 off
        /// a text file. Off by default.
        /// </summary>
        /// <remarks>
        /// Only a file where every byte has even parity is changed; the side file then holds the
        /// source's parity key as <c>true</c>, and a copy back onto such a source puts the bit
        /// back. A file where not every byte has even parity (a mixed or binary file) is copied as
        /// it is, without the key, and <see cref="FileCopyResult.ParityNote"/> says so.
        /// </remarks>
        public bool StripTextParity { get; init; }

        /// <summary>
        /// Gets what the caller already did about the text parity while writing the copy. Only read with
        /// <see cref="StripTextParity"/> on and a copy the parity rule applies to.
        /// </summary>
        /// <remarks>
        /// <see cref="CallerTextParity.None"/> (the default): the copy is read back, checked and written again stripped.
        /// The other two open the copy neither to read nor to write: the caller checked the bytes itself (with
        /// <see cref="TextParity.IsEvenThroughout"/>) and wrote the copy once, stripped (<see cref="TextParity.Strip"/>)
        /// or not. Asked for by RetroCommander (its BUGS.md B10, 2026-12-06): a brand-new file opened three times was
        /// once held by another program between the opens, and the copy failed.
        /// </remarks>
        public CallerTextParity CallerParity { get; init; }
    }

    /// <summary>
    /// What a caller already did about the text parity of a copy it wrote (<see cref="FileCopyOptions.CallerParity"/>).
    /// </summary>
    public enum CallerTextParity
    {
        /// <summary>
        /// Nothing: the copy is read back and stripped by the copy rule.
        /// </summary>
        None = 0,

        /// <summary>
        /// Every byte had even parity and the copy was written with bit 7 taken off; the side file gets the parity key.
        /// </summary>
        Stripped = 1,

        /// <summary>
        /// Not every byte had even parity, so the copy was written as it is; no key, and the result's note says why.
        /// </summary>
        NotEvenThroughout = 2,
    }

    /// <summary>
    /// Copies a file between any two sources and keeps its properties: on the file when the target
    /// holds properties, in a side file beside it when it does not.
    /// </summary>
    /// <remarks>
    /// <para><b>The rule (agreed with RetroCommander, FILE-SOURCES.md part 5)</b></para>
    /// Whether a source holds properties is its own declaration (<see cref="FileSourceDescription.Properties"/>:
    /// <see cref="FileSystemCapabilities.SupportsExtendedAttributes"/> with keys named). No format is named here.
    ///  - From a source that holds properties, they are read from the file; from one that does not,
    ///    from the side file beside it (<see cref="SideFile"/>), when there is one.
    ///  - Into a source that holds properties, the ones a write there puts back
    ///    (<see cref="FileSystemCapabilities.WritablePropertyKeys"/>: for NDFS the access word and the
    ///    created, last read and last written dates) are written with the content, through
    ///    <see cref="IFileSource.WriteAsync"/>, so the disk's own write rules decide the rest (where
    ///    the file goes, its size, its owner from the folder). Ronny, 2026-11-29: a copy gets these
    ///    back, from another disk or from a side file.
    ///  - The others it names and lets change are then set with
    ///    <see cref="IFileSource.SetPropertiesAsync"/>, which checks each value first.
    ///  - A side file holds only the keys the source names (its
    ///    <see cref="FileSystemCapabilities.SupportedPropertyKeys"/>).
    ///  - Into a source that does not, they are written to a side file beside the copy, so a later
    ///    copy back onto a disk gets them again.
    /// </remarks>
    public static class FileCopy
    {
        /// <summary>
        /// Copies one file and its properties.
        /// </summary>
        /// <param name="from">
        /// The source to copy from.
        /// </param>
        /// <param name="fromPath">
        /// The file's path there.
        /// </param>
        /// <param name="to">
        /// The source to copy to.
        /// </param>
        /// <param name="toPath">
        /// The copy's path there.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// What happened to the properties.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown when reading, writing or a property change fails, or a side file is there but
        /// cannot be read. A property refused by the target's check fails the copy after the file is
        /// written, with the reason, rather than leaving it without saying so.
        /// </exception>
        public static Task<FileCopyResult> CopyWithPropertiesAsync(IFileSource from, string fromPath, IFileSource to, string toPath, CancellationToken cancellationToken = default)
        {
            return CopyWithPropertiesAsync(from, fromPath, to, toPath, FileCopyOptions.Default, cancellationToken);
        }

        /// <summary>
        /// Copies one file and its properties, with choices.
        /// </summary>
        /// <param name="from">
        /// The source to copy from.
        /// </param>
        /// <param name="fromPath">
        /// The file's path there.
        /// </param>
        /// <param name="to">
        /// The source to copy to.
        /// </param>
        /// <param name="toPath">
        /// The copy's path there.
        /// </param>
        /// <param name="options">
        /// The choices, such as <see cref="FileCopyOptions.StripTextParity"/>.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// What happened to the properties and the parity.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown as for the copy without options, and with <see cref="FileSourceError.InvalidValue"/>
        /// when the side file asks for parity to be put back on a file that has a byte with bit 7
        /// already set; that is found before anything is written to the target.
        /// </exception>
        public static async Task<FileCopyResult> CopyWithPropertiesAsync(IFileSource from, string fromPath, IFileSource to, string toPath, FileCopyOptions options, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(from);
            ArgumentNullException.ThrowIfNull(to);
            ArgumentNullException.ThrowIfNull(options);
            FileSystemCapabilities toCaps = to.Describe().Properties;
            IReadOnlyDictionary<string, string>? properties = Holds(toCaps)
                ? await ReadPropertiesAsync(from, fromPath, cancellationToken).ConfigureAwait(false)
                : null;

            if (MayStrip(from.Describe().Properties, toCaps, options) || AsksForParity(properties, toCaps))
            {
                // The bytes may change on the way: write them as they are, then let the carry step
                // change them and write once more, so the parity rule is written once, there.
                if (AsksForParity(properties, toCaps))
                {
                    // Parity is to be put back, so every byte must be 7-bit. That is checked here,
                    // BEFORE anything is written to the target: a refused copy leaves the target
                    // as it was (no new file, an old file of that name untouched). Until December
                    // 2026 the check came in the carry step, after the bytes were already written.
                    byte[] sourceBytes = await ReadAllAsync(from, fromPath, cancellationToken).ConfigureAwait(false);
                    ThrowWhenEightBit(sourceBytes, fromPath, toPath, toCaps);

                    await to.WriteAsync(toPath, new MemoryStream(sourceBytes, false), null, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    Stream raw = await from.OpenReadAsync(fromPath, cancellationToken).ConfigureAwait(false);
                    await using (raw.ConfigureAwait(false))
                    {
                        await to.WriteAsync(toPath, raw, null, cancellationToken).ConfigureAwait(false);
                    }
                }

                return await CarryPropertiesAsync(from, fromPath, to, toPath, options, cancellationToken).ConfigureAwait(false);
            }

            Dictionary<string, string>? restore = properties == null ? null : WrittenBack(properties, toCaps);

            // Into a disk: the content and the properties a write puts back go in one write.
            Stream content = await from.OpenReadAsync(fromPath, cancellationToken).ConfigureAwait(false);
            await using (content.ConfigureAwait(false))
            {
                await to.WriteAsync(toPath, content, restore != null && restore.Count > 0 ? restore : null, cancellationToken).ConfigureAwait(false);
            }

            if (properties == null || restore == null)
            {
                return await CarryPropertiesAsync(from, fromPath, to, toPath, cancellationToken).ConfigureAwait(false);
            }

            return await ChangeTheRestAsync(properties, restore, to, toPath, toCaps, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Carries a file's properties onto a copy that is already written, by the same rule as
        /// <see cref="CopyWithPropertiesAsync(IFileSource, string, IFileSource, string, CancellationToken)"/>.
        /// </summary>
        /// <param name="from">
        /// The source the file came from.
        /// </param>
        /// <param name="fromPath">
        /// The file's path there.
        /// </param>
        /// <param name="to">
        /// The source the copy is on.
        /// </param>
        /// <param name="toPath">
        /// The path the copy is stored under there (the path the target really used, which can
        /// differ from the name asked for).
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// What happened to the properties.
        /// </returns>
        /// <remarks>
        /// For a caller that writes the content itself (to report progress, convert text, or pick a
        /// name), so the property rule is still written once, here.
        /// <para>
        /// The properties a write on the target puts back (its
        /// <see cref="FileSystemCapabilities.WritablePropertyKeys"/>) can only be given with a write, so
        /// when there are any, the copy is read back and written once more with them. The bytes stay
        /// the ones the caller wrote.
        /// </para>
        /// </remarks>
        /// <exception cref="FileSourceException">
        /// Thrown when reading or setting a property fails, or a side file is there but cannot be read.
        /// </exception>
        public static Task<FileCopyResult> CarryPropertiesAsync(IFileSource from, string fromPath, IFileSource to, string toPath, CancellationToken cancellationToken = default)
        {
            return CarryPropertiesAsync(from, fromPath, to, toPath, FileCopyOptions.Default, cancellationToken);
        }

        /// <summary>
        /// Carries a file's properties onto a copy that is already written, by the same rule as
        /// <see cref="CopyWithPropertiesAsync(IFileSource, string, IFileSource, string, FileCopyOptions, CancellationToken)"/>,
        /// with choices.
        /// </summary>
        /// <param name="from">
        /// The source the file came from.
        /// </param>
        /// <param name="fromPath">
        /// The file's path there.
        /// </param>
        /// <param name="to">
        /// The source the copy is on.
        /// </param>
        /// <param name="toPath">
        /// The path the copy is stored under there.
        /// </param>
        /// <param name="options">
        /// The choices, such as <see cref="FileCopyOptions.StripTextParity"/>.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// What happened to the properties and the parity.
        /// </returns>
        /// <remarks>
        /// <para>
        /// The parity rule, for a source that declares a <see cref="FileSystemCapabilities.TextParityKey"/>
        /// (an NDFS disk image):
        /// </para>
        /// <list type="bullet">
        ///   <item><description>Out of it into a place that keeps a side file, with
        ///   <see cref="FileCopyOptions.StripTextParity"/>: when every byte of the copy has even
        ///   parity, bit 7 is taken off every byte, the copy is written again, and the side file
        ///   holds the key as <c>true</c>. Otherwise the copy is left as it is, the key is not
        ///   written, and <see cref="FileCopyResult.ParityNote"/> says why.</description></item>
        ///   <item><description>Into it, from a side file that holds the key as <c>true</c>: bit 7
        ///   is set on every byte so that each has even parity, and the copy is written
        ///   again.</description></item>
        /// </list>
        /// </remarks>
        /// <exception cref="FileSourceException">
        /// Thrown when reading or setting a property fails, or a side file is there but cannot be
        /// read; with <see cref="FileSourceError.InvalidValue"/> when the side file asks for parity
        /// on a copy that has a byte with bit 7 set (the copy is then left as the caller wrote it).
        /// </exception>
        public static async Task<FileCopyResult> CarryPropertiesAsync(IFileSource from, string fromPath, IFileSource to, string toPath, FileCopyOptions options, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(from);
            ArgumentNullException.ThrowIfNull(to);
            ArgumentNullException.ThrowIfNull(options);
            FileSystemCapabilities fromCaps = from.Describe().Properties;
            FileSystemCapabilities toCaps = to.Describe().Properties;

            IReadOnlyDictionary<string, string>? properties = await ReadPropertiesAsync(from, fromPath, cancellationToken).ConfigureAwait(false);

            // Out of a disk that stores text with parity: take it off when asked and when every
            // byte has it; the side file then says so.
            bool stripped = false;
            string parityNote = string.Empty;
            if (MayStrip(fromCaps, toCaps, options))
            {
                // The caller may have checked and stripped the bytes itself while writing, so the copy
                // is not opened again (FileCopyOptions.CallerParity).
                bool even;
                if (options.CallerParity == CallerTextParity.None)
                {
                    byte[] bytes = await ReadAllAsync(to, toPath, cancellationToken).ConfigureAwait(false);
                    even = TextParity.IsEvenThroughout(bytes);
                    if (even)
                    {
                        TextParity.Strip(bytes);
                        await to.WriteAsync(toPath, new MemoryStream(bytes, false), null, cancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    even = options.CallerParity == CallerTextParity.Stripped;
                }

                if (even)
                {
                    Dictionary<string, string> withParity = properties == null
                        ? new Dictionary<string, string>(StringComparer.Ordinal)
                        : new Dictionary<string, string>(properties, StringComparer.Ordinal);
                    withParity[fromCaps.TextParityKey] = "true";
                    properties = withParity;
                    stripped = true;
                }
                else
                {
                    parityNote = "Not every byte of " + fromPath + " has even parity in bit 7, so it is not a SINTRAN text file: copied as it is, parity not taken off.";
                }
            }

            if (properties == null || properties.Count == 0)
            {
                return new FileCopyResult { ParityNote = parityNote };
            }

            List<string> carried = new List<string>();
            List<string> notCarried = new List<string>();
            if (!Holds(toCaps))
            {
                // A place without properties keeps them all beside the copy, in the source's own
                // kinds, so nothing is lost on the way back.
                // Between two such places the side file is copied as it is: its own values say
                // their kinds, and a number must stay a number for the program that reads it.
                string? text = Holds(fromCaps) ? null : await SideFile.ReadTextAsync(from, fromPath, cancellationToken).ConfigureAwait(false);
                if (text != null)
                {
                    await SideFile.WriteTextAsync(to, toPath, text, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    FileSystemCapabilities? kinds = Holds(fromCaps) ? WithParityKind(fromCaps) : null;
                    await SideFile.WriteAsync(to, toPath, properties, kinds, cancellationToken).ConfigureAwait(false);
                }

                using IEnumerator<KeyValuePair<string, string>> all = properties.GetEnumerator();
                while (all.MoveNext())
                {
                    carried.Add(all.Current.Key);
                }

                SideFile.Split(toPath, out string folder, out string name);
                return new FileCopyResult { Carried = carried, SideFilePath = SideFile.Join(folder, SideFile.NameFor(name)), ParityStripped = stripped, ParityNote = parityNote };
            }

            // Into a disk that stores text with parity, from a side file that says the host copy
            // had it taken off: put it back. The key itself is used up here, not set on the disk.
            bool addParity = AsksForParity(properties, toCaps);
            if (addParity)
            {
                Dictionary<string, string> rest = new Dictionary<string, string>(properties, StringComparer.Ordinal);
                rest.Remove(toCaps.TextParityKey);
                properties = rest;
            }

            // The content is already written by the caller, so the properties a write puts back
            // need the file written once more, with them: the disk applies its own write rules.
            Dictionary<string, string> restore = WrittenBack(properties, toCaps);
            if (restore.Count > 0 || addParity)
            {
                byte[] written = await ReadAllAsync(to, toPath, cancellationToken).ConfigureAwait(false);
                if (addParity)
                {
                    int eightBit = TextParity.FirstEightBitByte(written);
                    if (eightBit >= 0)
                    {
                        throw new FileSourceException(FileSourceError.InvalidValue, toPath,
                            "The side file of " + fromPath + " says " + toCaps.TextParityKey + " = true, but byte " + eightBit +
                            " already has bit 7 set, so even parity cannot be put back. The copy on the disk is left without parity.");
                    }

                    TextParity.Add(written);
                }

                await to.WriteAsync(toPath, new MemoryStream(written, false), restore.Count > 0 ? restore : null, cancellationToken).ConfigureAwait(false);
            }

            FileCopyResult changed = await ChangeTheRestAsync(properties, restore, to, toPath, toCaps, cancellationToken).ConfigureAwait(false);
            if (!addParity)
            {
                return changed;
            }

            List<string> allCarried = new List<string>(changed.Carried);
            allCarried.Add(toCaps.TextParityKey);
            return new FileCopyResult { Carried = allCarried, NotCarried = changed.NotCarried, ParityAdded = true };
        }

        /// <summary>
        /// Checks, BEFORE anything is written, that a file can be copied onto a target that stores
        /// text with parity: when the file's side file asks for the parity to be put back, every byte
        /// must be 7-bit.
        /// </summary>
        /// <param name="from">
        /// The source the file comes from.
        /// </param>
        /// <param name="fromPath">
        /// The file's path there.
        /// </param>
        /// <param name="to">
        /// The source the copy goes to.
        /// </param>
        /// <param name="toPath">
        /// The path the copy is to have there, for the message.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// A task that ends when the check is done.
        /// </returns>
        /// <remarks>
        /// <see cref="CopyWithPropertiesAsync(IFileSource, string, IFileSource, string, FileCopyOptions, CancellationToken)"/>
        /// does this itself. A caller that writes the content itself and then calls
        /// <see cref="CarryPropertiesAsync(IFileSource, string, IFileSource, string, FileCopyOptions, CancellationToken)"/>
        /// (RetroCommander) calls this first: the carry step only sees the file after it is written,
        /// so a refusal there comes too late to keep the target as it was. Nothing is read when the
        /// target has no parity key or the side file does not ask for parity.
        /// </remarks>
        /// <exception cref="FileSourceException">
        /// Thrown with <see cref="FileSourceError.InvalidValue"/> when the side file asks for parity and
        /// a byte already has bit 7 set; also when reading fails.
        /// </exception>
        public static async Task CheckParityCanBePutBackAsync(IFileSource from, string fromPath, IFileSource to, string toPath, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(from);
            ArgumentNullException.ThrowIfNull(to);
            FileSystemCapabilities toCaps = to.Describe().Properties;
            if (toCaps.TextParityKey.Length == 0 || !Holds(toCaps))
            {
                return;
            }

            IReadOnlyDictionary<string, string>? properties = await ReadPropertiesAsync(from, fromPath, cancellationToken).ConfigureAwait(false);
            if (!AsksForParity(properties, toCaps))
            {
                return;
            }

            byte[] content = await ReadAllAsync(from, fromPath, cancellationToken).ConfigureAwait(false);
            ThrowWhenEightBit(content, fromPath, toPath, toCaps);
        }

        // Refuses bytes that already have bit 7 set when parity is to be put back on them.
        private static void ThrowWhenEightBit(byte[] content, string fromPath, string toPath, FileSystemCapabilities toCaps)
        {
            int eightBit = TextParity.FirstEightBitByte(content);
            if (eightBit >= 0)
            {
                throw new FileSourceException(FileSourceError.InvalidValue, toPath,
                    "The side file of " + fromPath + " says " + toCaps.TextParityKey + " = true, but byte " + eightBit +
                    " already has bit 7 set, so even parity cannot be put back. Nothing was written to " + toPath + ".");
            }
        }

        // Whether this copy may take the parity off: asked for, out of a source that stores text
        // with parity, into a place that keeps a side file (so the key can say it was taken off).
        private static bool MayStrip(FileSystemCapabilities fromCaps, FileSystemCapabilities toCaps, FileCopyOptions options)
        {
            return options.StripTextParity && fromCaps.TextParityKey.Length > 0 && !Holds(toCaps);
        }

        // Whether the properties (from a side file) ask for the parity to be put back on a target
        // that stores text with parity.
        private static bool AsksForParity(IReadOnlyDictionary<string, string>? properties, FileSystemCapabilities toCaps)
        {
            return properties != null
                && toCaps.TextParityKey.Length > 0
                && properties.TryGetValue(toCaps.TextParityKey, out string? value)
                && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }

        // The source's descriptions with its parity key described as a yes/no, so a side file
        // holds it as JSON true, not as the text "true".
        private static FileSystemCapabilities WithParityKind(FileSystemCapabilities caps)
        {
            if (caps.TextParityKey.Length == 0 || caps.Describe(caps.TextParityKey) != null)
            {
                return caps;
            }

            List<OptionDescription> descriptions = new List<OptionDescription>(caps.PropertyDescriptions.Count + 1);
            for (int i = 0; i < caps.PropertyDescriptions.Count; i++)
            {
                descriptions.Add(caps.PropertyDescriptions[i]);
            }

            descriptions.Add(new OptionDescription
            {
                Id = caps.TextParityKey,
                Label = "Parity",
                Description = "The file is stored with even parity in bit 7 on the disk; the host copy is kept without it.",
                Kind = OptionKind.Flag,
                CanChange = false,
            });

            return new FileSystemCapabilities
            {
                SupportsExtendedAttributes = caps.SupportsExtendedAttributes,
                SupportedPropertyKeys = caps.SupportedPropertyKeys,
                WritablePropertyKeys = caps.WritablePropertyKeys,
                PropertyDescriptions = descriptions,
                TextParityKey = caps.TextParityKey,
            };
        }

        // The whole content of a file.
        private static async Task<byte[]> ReadAllAsync(IFileSource source, string path, CancellationToken cancellationToken)
        {
            Stream back = await source.OpenReadAsync(path, cancellationToken).ConfigureAwait(false);
            await using (back.ConfigureAwait(false))
            {
                using MemoryStream copy = new MemoryStream();
                await back.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
                return copy.ToArray();
            }
        }

        // From a source that holds properties, the keys it names; from one that does not, its side file.
        private static async Task<IReadOnlyDictionary<string, string>?> ReadPropertiesAsync(IFileSource from, string fromPath, CancellationToken cancellationToken)
        {
            FileSystemCapabilities fromCaps = from.Describe().Properties;
            if (!Holds(fromCaps))
            {
                return await SideFile.ReadAsync(from, fromPath, cancellationToken).ConfigureAwait(false);
            }

            IReadOnlyDictionary<string, string> all = await from.GetPropertiesAsync(fromPath, cancellationToken).ConfigureAwait(false);
            Dictionary<string, string> named = new Dictionary<string, string>(StringComparer.Ordinal);
            using IEnumerator<KeyValuePair<string, string>> e = all.GetEnumerator();
            while (e.MoveNext())
            {
                if (fromCaps.SupportsProperty(e.Current.Key))
                {
                    named[e.Current.Key] = e.Current.Value;
                }
            }

            return named;
        }

        // The given properties a write on the target puts back.
        private static Dictionary<string, string> WrittenBack(IReadOnlyDictionary<string, string> properties, FileSystemCapabilities toCaps)
        {
            Dictionary<string, string> restore = new Dictionary<string, string>(StringComparer.Ordinal);
            string[] keys = toCaps.WritablePropertyKeys;
            for (int i = 0; i < keys.Length; i++)
            {
                if (toCaps.SupportsProperty(keys[i]) && properties.TryGetValue(keys[i], out string? value))
                {
                    restore[keys[i]] = value;
                }
            }

            return restore;
        }

        // After the write: the changeable keys the write did not put back, set in place; the rest reported.
        private static async Task<FileCopyResult> ChangeTheRestAsync(IReadOnlyDictionary<string, string> properties, Dictionary<string, string> restored, IFileSource to, string toPath, FileSystemCapabilities toCaps, CancellationToken cancellationToken)
        {
            List<string> carried = new List<string>();
            List<string> notCarried = new List<string>();
            Dictionary<string, string> changes = new Dictionary<string, string>(StringComparer.Ordinal);
            using (IEnumerator<KeyValuePair<string, string>> e = properties.GetEnumerator())
            {
                while (e.MoveNext())
                {
                    OptionDescription? description = toCaps.Describe(e.Current.Key);
                    if (restored.ContainsKey(e.Current.Key))
                    {
                        carried.Add(e.Current.Key);
                    }
                    else if (description != null && description.ReadableFormOf.Length > 0 && restored.ContainsKey(description.ReadableFormOf))
                    {
                        // The readable form of a value the write already put back (the access
                        // letters after the access word): setting it too would undo the word.
                        carried.Add(e.Current.Key);
                    }
                    else if (toCaps.SupportsProperty(e.Current.Key) && description != null && description.CanChange)
                    {
                        changes[e.Current.Key] = e.Current.Value;
                        carried.Add(e.Current.Key);
                    }
                    else
                    {
                        notCarried.Add(e.Current.Key);
                    }
                }
            }

            if (changes.Count > 0)
            {
                await to.SetPropertiesAsync(toPath, changes, cancellationToken).ConfigureAwait(false);
            }

            return new FileCopyResult { Carried = carried, NotCarried = notCarried };
        }

        private static bool Holds(FileSystemCapabilities caps) => caps.SupportsExtendedAttributes && caps.SupportedPropertyKeys.Length > 0;
    }
}
