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
using RetroIO.Storage.Core;
using RetroIO.Storage.Local.BlockDevices;
using RetroIO.Storage.Local.FileSystems;

namespace RetroIO.Storage.Local.Drivers
{
    /// <summary>
    /// Unified driver for Commodore disk images (D64, D71, D81).
    /// Thin wrapper that composes GenericBlockDevice + CbmDosFileSystem.
    /// Replaces separate D64Driver, D71Driver, and D81Driver classes.
    /// </summary>
    public sealed class CommodoreDiskDriver : ISpaceReport, IFileSystemDriver, IExtendedAttributeSupport, IRawDirectoryNames
    {
        private GenericBlockDevice? _blockDevice;
        private CbmDosFileSystem? _filesystem;
        private BlockDeviceDescriptor? _descriptor;

        /// <summary>
        /// Gets the file system type of the mounted CBM DOS file system, or <c>CBM-DOS</c> when nothing is mounted.
        /// </summary>
        public string FileSystemType => _filesystem?.FileSystemType ?? "CBM-DOS";

        /// <inheritdoc/>
        public bool TryGetSpace(out long freeBytes, out long totalBytes)
        {
            freeBytes = 0;
            totalBytes = 0;
            if (_filesystem == null)
            {
                return false;
            }

            // Blocks are 256-byte sectors; each keeps 2 bytes for the link to the next.
            freeBytes = _filesystem.GetBlocksFree() * 256L;
            totalBytes = _filesystem.GetBlocksTotal() * 256L;
            return true;
        }

        /// <summary>
        /// Gets the disk name of the mounted image, or an empty string when nothing is mounted.
        /// </summary>
        public string VolumeLabel => _filesystem?.VolumeLabel ?? string.Empty;
        /// <summary>
        /// Gets an empty string, because CBM DOS keeps the file type apart from the file name.
        /// </summary>
        public string ExtensionSeparator => _filesystem?.ExtensionSeparator ?? "";

        /// <summary>
        /// Gets the capability flags of this driver.
        /// </summary>
        /// <remarks>
        /// Always set: read, directory listing, file types, PETSCII names, file locking, volume label,
        /// block read and block allocation map. Write is added when <see cref="CanWrite"/> is <c>true</c>.
        /// The subdirectory flag is set for D81 images. A D81 is recognised by the name of the descriptor
        /// chosen at mount time, because every read of <see cref="BlockDeviceDescriptor.D81"/> returns a new instance.
        /// </remarks>
        public DriverCapabilities Capabilities
        {
            get
            {
                DriverCapabilities caps = DriverCapabilities.Read |
                                          DriverCapabilities.ListDirectory |
                                          DriverCapabilities.FileTypes |
                                          DriverCapabilities.PetsciiEncoding |
                                          DriverCapabilities.FileLocking |
                                          DriverCapabilities.VolumeLabel |
                                          DriverCapabilities.BlockRead |
                                          DriverCapabilities.BlockAllocationMap;

                // A partition on a D81 that is formatted is a directory; it cannot be made here yet.
                if (_descriptor != null && _descriptor.Name == BlockDeviceDescriptor.D81.Name)
                {
                    caps |= DriverCapabilities.Subdirectories;
                }

                // Write is available for the implemented formats (D64/D81) on a read-write mount.
                if (CanWrite)
                {
                    caps |= DriverCapabilities.Write;
                }

                return caps;
            }
        }

        /// <summary>
        /// Gets <c>true</c>, because this driver reads files.
        /// </summary>
        public bool CanRead => true;

        // Writable when mounted read-write. D64, D71 and D81 write paths are all implemented and
        // validated against c1541.
        /// <summary>
        /// Gets true when the image is mounted read-write.
        /// </summary>
        public bool CanWrite => _blockDevice != null && !_blockDevice.IsReadOnly && _descriptor != null;

        /// <summary>
        /// Gets <c>true</c>, because this driver can read and write raw blocks of the image.
        /// </summary>
        public bool HasBlockAccess => true;

        /// <summary>
        /// Picks the disk format from the image size, mounts the block device and initializes the CBM DOS file system.
        /// </summary>
        /// <param name="imageStream">
        /// The stream holding the disk image.
        /// </param>
        /// <param name="readOnly">
        /// True to mount read-only.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="imageStream"/> is null.
        /// </exception>
        /// <exception cref="InvalidDataException">
        /// Thrown when the image size matches no D64, D71 or D81 size.
        /// </exception>
        public void Mount(Stream imageStream, bool readOnly)
        {
            if (imageStream == null)
            {
                throw new ArgumentNullException(nameof(imageStream));
            }

            // 1. Detect descriptor from image size
            _descriptor = DetectDescriptor(imageStream.Length);

            // 2. Mount block device with descriptor
            _blockDevice = new GenericBlockDevice(_descriptor);
            _blockDevice.Mount(imageStream, readOnly);

            // 3. Determine directory/BAM track based on format
            // Note: Compare by name since BlockDeviceDescriptor properties return new instances
            int directoryTrack;
            int bamTrack;

            if (_descriptor.Name.Contains("D81"))
            {
                directoryTrack = 40;
                bamTrack = 40;
            }
            else
            {
                directoryTrack = 18;
                bamTrack = 18;
            }

            // 4. Mount filesystem
            _filesystem = new CbmDosFileSystem(directoryTrack, bamTrack);
            _filesystem.Initialize(_blockDevice);
        }

        /// <summary>
        /// Detects the correct descriptor based on image size.
        /// </summary>
        private BlockDeviceDescriptor DetectDescriptor(long imageSize)
        {
            // Check for exact match or match with error table
            return imageSize switch
            {
                174848 => BlockDeviceDescriptor.D64_35Track,
                175531 => BlockDeviceDescriptor.D64_35Track, // With error table (683 bytes)
                196608 => BlockDeviceDescriptor.D64_40Track,
                197376 => BlockDeviceDescriptor.D64_40Track, // With error table (768 bytes)
                205312 => BlockDeviceDescriptor.D64_42Track,
                206114 => BlockDeviceDescriptor.D64_42Track, // With error table (802 bytes)
                349696 => BlockDeviceDescriptor.D71,
                351062 => BlockDeviceDescriptor.D71, // With error table (1366 bytes)
                819200 => BlockDeviceDescriptor.D81,
                822400 => BlockDeviceDescriptor.D81, // With error table (3200 bytes)
                _ => throw new InvalidDataException(
                    $"Unknown Commodore disk image size: {imageSize} bytes. " +
                    "Supported formats: D64 (35/40/42 tracks), D71 (70 tracks), D81 (80 tracks).")
            };
        }

        // ===================================================================
        // FILE OPERATIONS - Delegate to Filesystem
        // ===================================================================

        /// <summary>
        /// Reads a whole file from the mounted CBM DOS file system.
        /// </summary>
        /// <param name="path">
        /// Name of the file.
        /// </param>
        /// <returns>
        /// The file contents.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when no image is mounted.
        /// </exception>
        public byte[] ReadFile(string path)
        {
            EnsureMounted();
            return _filesystem!.ReadFile(path);
        }

        /// <summary>
        /// Writes a file to the mounted CBM DOS file system.
        /// </summary>
        /// <param name="path">
        /// Name of the file.
        /// </param>
        /// <param name="data">
        /// The file contents.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when no image is mounted.
        /// </exception>
        public void WriteFile(string path, byte[] data)
        {
            EnsureMounted();
            _filesystem!.WriteFile(path, data);
        }

        /// <summary>
        /// Deletes a file from the mounted CBM DOS file system.
        /// </summary>
        /// <param name="path">
        /// Name of the file.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when no image is mounted.
        /// </exception>
        public void DeleteFile(string path)
        {
            EnsureMounted();
            _filesystem!.DeleteFile(path);
        }

        /// <summary>
        /// Renames a file in the mounted CBM DOS file system.
        /// </summary>
        /// <param name="oldPath">
        /// Current name of the file.
        /// </param>
        /// <param name="newPath">
        /// New name of the file.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when no image is mounted.
        /// </exception>
        public void RenameFile(string oldPath, string newPath)
        {
            EnsureMounted();
            _filesystem!.Rename(oldPath, newPath);
        }

        /// <summary>
        /// Lists the directory of the mounted CBM DOS file system.
        /// </summary>
        /// <param name="path">
        /// Directory path.
        /// </param>
        /// <returns>
        /// The directory entries.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when no image is mounted.
        /// </exception>
        public DirectoryEntry[] ListDirectory(string path)
        {
            EnsureMounted();
            return _filesystem!.ListDirectory(path);
        }

        /// <summary>
        /// Gets metadata of a file in the mounted CBM DOS file system.
        /// </summary>
        /// <param name="path">
        /// Name of the file.
        /// </param>
        /// <returns>
        /// The metadata, or <c>null</c> when the file system does not find <paramref name="path"/>.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when no image is mounted.
        /// </exception>
        public FileMetadata? GetMetadata(string path)
        {
            EnsureMounted();
            return _filesystem!.GetMetadata(path);
        }

        // ===================================================================
        // EXTENDED ATTRIBUTES - the file type and the locked flag, for .xat files
        // ===================================================================

        /// <summary>
        /// The property key of the file type: <c>DEL</c>, <c>SEQ</c>, <c>PRG</c>, <c>USR</c>, <c>REL</c> or <c>CBM</c>.
        /// </summary>
        public const string FileTypeKey = "cbm.file_type";

        /// <summary>
        /// The property key of the locked flag (bit 6 of the type byte).
        /// </summary>
        public const string LockedKey = "cbm.locked";

        /// <summary>
        /// The property key that says whether a file is a GEOS file.
        /// </summary>
        /// <remarks>
        /// A GEOS file is read as a .CVT file, and a .CVT file is written as the GEOS file it holds. This
        /// key tells such a file from a .CVT file kept as a plain program: with <c>false</c>,
        /// <see cref="WriteFileWithProperties"/> stores the bytes as they are. It cannot be changed in place.
        /// </remarks>
        public const string GeosKey = "cbm.geos";

        /// <summary>
        /// The property key of the record length of a REL file, 1 to 254; 0 for any other file.
        /// </summary>
        /// <remarks>
        /// It is needed to write a REL file, because the data alone does not say it. It cannot be changed in place.
        /// </remarks>
        public const string RecordLengthKey = "cbm.record_length";

        /// <summary>
        /// Tells whether a write would take these bytes as a .CVT file and make the GEOS file it holds.
        /// </summary>
        /// <param name="data">
        /// The whole file.
        /// </param>
        /// <returns>
        /// <c>true</c> for a sound .CVT file; <c>false</c> for anything else, which is stored as it is.
        /// </returns>
        /// <remarks>
        /// For a program that must pick the name before it writes: GEOS names have no ".CVT".
        /// </remarks>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="data"/> is <c>null</c>.
        /// </exception>
        public static bool IsGeosConvertFile(byte[] data)
        {
            ArgumentNullException.ThrowIfNull(data);
            return GeosConvertFile.TryParse(data, out _);
        }

        /// <summary>
        /// Gets the property keys: file type, locked flag and record length, all written back, and the GEOS flag.
        /// </summary>
        /// <returns>
        /// The capabilities.
        /// </returns>
        public FileSystemCapabilities GetCapabilities()
        {
            return new FileSystemCapabilities
            {
                SupportsExtendedAttributes = true,
                SupportedPropertyKeys = new[] { FileTypeKey, LockedKey, GeosKey, RecordLengthKey },
                WritablePropertyKeys = new[] { FileTypeKey, LockedKey, RecordLengthKey },
                PropertyDescriptions = PropertyDescriptionList,
            };
        }

        /// <summary>
        /// Changes a file's type and locked flag in place, in its directory entry; the file's blocks
        /// are not touched.
        /// </summary>
        /// <param name="path">
        /// Name of the file.
        /// </param>
        /// <param name="changes">
        /// New values for <see cref="FileTypeKey"/> and <see cref="LockedKey"/>; a key not given
        /// keeps its value.
        /// </param>
        /// <exception cref="FileNotFoundException">
        /// Thrown when there is no such file.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when the type is not DEL, SEQ, PRG or USR.
        /// </exception>
        public void SetFileProperties(string path, IReadOnlyDictionary<string, object> changes)
        {
            EnsureMounted();
            ExtendedAttributeValues.CheckChanges(GetCapabilities(), changes);
            IDictionary<string, object> current = GetFileProperties(path) ?? throw new FileNotFoundException("File not found: " + path);
            Dictionary<string, object> merged = new Dictionary<string, object>(current, StringComparer.Ordinal);
            using IEnumerator<KeyValuePair<string, object>> e = changes.GetEnumerator();
            while (e.MoveNext())
            {
                merged[e.Current.Key] = e.Current.Value;
            }

            ExtendedAttributeValues.TryGetString(merged, FileTypeKey, out string type);
            ExtendedAttributeValues.TryGetBool(merged, LockedKey, out bool locked);
            _filesystem!.SetFileType(path, type, locked);
        }

        // The two properties. The type's choices are the four a file can be given (CBM DOS 2.6:
        // DEL, SEQ, PRG, USR). A REL file reads as such and can be written with its record length, but no
        // file is changed to or from REL in place, because that type has side sectors.
        private static readonly OptionDescription[] PropertyDescriptionList =
        {
            new OptionDescription
            {
                Id = FileTypeKey,
                Label = "File type",
                Description = "The type in the directory entry, shown after the name in a listing. Changing it rewrites only the directory entry.",
                Kind = OptionKind.Choice,
                Default = "PRG",
                Choices = new[] { "DEL", "SEQ", "PRG", "USR" },
                ChoiceLabels = new[] { "DEL (deleted)", "SEQ (sequential data)", "PRG (program)", "USR (user)" },
            },
            new OptionDescription
            {
                Id = LockedKey,
                Label = "Locked",
                Description = "Bit 6 of the type byte: a locked file cannot be scratched, and the listing shows it with a less-than sign after the type.",
                Kind = OptionKind.Flag,
                Default = "false",
            },
            new OptionDescription
            {
                Id = GeosKey,
                Label = "GEOS file",
                Description = "The file belongs to GEOS and has an info block with its icon. It is copied out as one .CVT file, and a .CVT file copied in becomes a GEOS file again.",
                Kind = OptionKind.Flag,
                Default = "false",
                CanChange = false,
            },
            new OptionDescription
            {
                Id = RecordLengthKey,
                Label = "Record length",
                Description = "The number of bytes in each record of a relative (REL) file, 1 to 254; 0 for any other file.",
                Kind = OptionKind.Number,
                Minimum = 0,
                Maximum = CbmDosFileSystem.LongestRecord,
                Default = "0",
                CanChange = false,
            },
        };

        /// <summary>
        /// Gets a file's type and locked flag.
        /// </summary>
        /// <param name="path">
        /// Name of the file.
        /// </param>
        /// <returns>
        /// The properties, or <c>null</c> when there is no such file.
        /// </returns>
        public IDictionary<string, object>? GetFileProperties(string path)
        {
            FileMetadata? metadata = GetMetadata(path);
            if (metadata == null)
            {
                return null;
            }

            return new Dictionary<string, object>
            {
                { FileTypeKey, metadata.FileType ?? string.Empty },
                { LockedKey, (metadata.Attributes ?? string.Empty).Contains('L') },
                { GeosKey, metadata.GetProperty<bool>("Geos") },
                { RecordLengthKey, metadata.GetProperty<int>("RecordLength") },
            };
        }

        /// <summary>
        /// Writes a file, then gives it the file type and locked flag from the properties.
        /// </summary>
        /// <param name="path">
        /// Name of the file.
        /// </param>
        /// <param name="data">
        /// The file contents.
        /// </param>
        /// <param name="propertyBag">
        /// The properties. A missing type means PRG and a missing flag not locked; for a GEOS file both
        /// come from the .CVT file. <see cref="GeosKey"/> <c>false</c> keeps a .CVT file as plain bytes.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when the type is REL without a record length from 1 to 254, is CBM, or is unknown. Nothing is written.
        /// </exception>
        public void WriteFileWithProperties(string path, byte[] data, IDictionary<string, object> propertyBag)
        {
            bool hasType = ExtendedAttributeValues.TryGetString(propertyBag, FileTypeKey, out string type);
            bool hasLocked = ExtendedAttributeValues.TryGetBool(propertyBag, LockedKey, out bool locked);
            bool relative = hasType && type == "REL";
            if (hasType && !relative && type != "DEL" && type != "SEQ" && type != "PRG" && type != "USR")
            {
                throw new ArgumentException("A written file can be DEL, SEQ, PRG, USR or REL, not " + type, nameof(propertyBag));
            }

            byte recordLength = relative ? RecordLengthOf(propertyBag) : (byte)0;

            EnsureMounted();
            bool plain = ExtendedAttributeValues.TryGetBool(propertyBag, GeosKey, out bool geos) && !geos;
            _filesystem!.StoreFile(path, data, unpackGeos: !plain && !relative, recordLength);
            if (!hasType && !hasLocked)
            {
                return;
            }

            // What was not asked for stays as the write made it.
            FileMetadata written = _filesystem.GetMetadata(path) ?? throw new FileNotFoundException("File not found: " + path);
            _filesystem.SetFileType(path, hasType ? type : written.FileType ?? "PRG", hasLocked ? locked : written.Attributes == "L");
        }

        // The value is a number, or its text when it comes from a .xat file.
        private static byte RecordLengthOf(IDictionary<string, object> propertyBag)
        {
            if (!propertyBag.TryGetValue(RecordLengthKey, out object? value)
                || !byte.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture, out byte length)
                || length < 1 || length > CbmDosFileSystem.LongestRecord)
            {
                throw new ArgumentException("A REL file needs " + RecordLengthKey + " from 1 to " + CbmDosFileSystem.LongestRecord, nameof(propertyBag));
            }

            return length;
        }

        /// <summary>
        /// Reads a file and its properties.
        /// </summary>
        /// <param name="path">
        /// Name of the file.
        /// </param>
        /// <param name="propertyBag">
        /// Receives the properties.
        /// </param>
        /// <returns>
        /// The file contents.
        /// </returns>
        public byte[] ReadFileWithProperties(string path, IDictionary<string, object> propertyBag)
        {
            byte[] data = ReadFile(path);
            ExtendedAttributeValues.CopyInto(GetFileProperties(path), propertyBag);
            return data;
        }

        // ===================================================================
        // RAW DIRECTORY - names as stored PETSCII bytes, for directory art
        // ===================================================================

        /// <summary>
        /// Reads every closed directory entry with its raw name bytes; see <see cref="CbmDosFileSystem.ReadRawDirectory"/>.
        /// </summary>
        /// <returns>
        /// The entries, in listing order.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when no image is mounted.
        /// </exception>
        public CbmRawDirectoryEntry[] ReadRawDirectory()
        {
            EnsureMounted();
            return _filesystem!.ReadRawDirectory();
        }

        /// <summary>
        /// Replaces one entry's 16 name bytes; see <see cref="CbmDosFileSystem.WriteRawName"/>.
        /// </summary>
        /// <param name="index">
        /// The entry's place in the listing.
        /// </param>
        /// <param name="name">
        /// Exactly 16 bytes, stored as given.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when no image is mounted.
        /// </exception>
        public void WriteRawName(int index, ReadOnlySpan<byte> name)
        {
            EnsureMounted();
            _filesystem!.WriteRawName(index, name);
        }

        /// <summary>
        /// Puts a closed DEL entry with a raw name at a place in the listing; see <see cref="CbmDosFileSystem.InsertDelEntry"/>.
        /// </summary>
        /// <param name="position">
        /// The place the new entry gets.
        /// </param>
        /// <param name="name">
        /// Exactly 16 bytes, stored as given.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when no image is mounted.
        /// </exception>
        public void InsertDelEntry(int position, ReadOnlySpan<byte> name)
        {
            EnsureMounted();
            _filesystem!.InsertDelEntry(position, name);
        }

        /// <summary>
        /// Reads the 16 raw bytes of the disk name.
        /// </summary>
        /// <returns>
        /// The disk name as stored.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when no image is mounted.
        /// </exception>
        public byte[] ReadRawDiskName()
        {
            EnsureMounted();
            return _filesystem!.ReadRawDiskName();
        }

        /// <summary>
        /// Reads the 2 raw bytes of the disk id.
        /// </summary>
        /// <returns>
        /// The disk id as stored.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when no image is mounted.
        /// </exception>
        public byte[] ReadRawDiskId()
        {
            EnsureMounted();
            return _filesystem!.ReadRawDiskId();
        }

        /// <summary>
        /// Replaces the disk name and id with raw bytes; see <see cref="CbmDosFileSystem.WriteRawDiskHeader"/>.
        /// </summary>
        /// <param name="name">
        /// Exactly 16 bytes, stored as given.
        /// </param>
        /// <param name="id">
        /// Exactly 2 bytes, stored as given.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when no image is mounted.
        /// </exception>
        public void WriteRawDiskHeader(ReadOnlySpan<byte> name, ReadOnlySpan<byte> id)
        {
            EnsureMounted();
            _filesystem!.WriteRawDiskHeader(name, id);
        }

        // ===================================================================
        // IRawDirectoryNames - the same raw access, as the general interface
        // ===================================================================

        // The type names of the low three bits of a directory type byte. 5 is a 1581 partition;
        // 6 and 7 are not defined by CBM DOS and are listed by their number.
        private static readonly string[] s_rawTypeNames = { "DEL", "SEQ", "PRG", "USR", "REL", "CBM", "TYPE6", "TYPE7" };

        /// <inheritdoc/>
        /// <remarks>
        /// Letters a-z and A-Z become 41h to 5Ah, the bytes a C64 stores when they are typed in its
        /// start-up character set; space, digits and the symbols 20h to 3Fh stay as they are. The same
        /// table names files written through <see cref="WriteFile"/>.
        /// </remarks>
        public byte[] EncodeText(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            byte[] bytes = new byte[text.Length];
            for (int i = 0; i < text.Length; i++)
            {
                if (!CbmDosFileSystem.TryAsciiToPetscii(text[i], out bytes[i]))
                {
                    throw new ArgumentException("No PETSCII byte for '" + text[i] + "' in text input; letters, digits, space and ! \" # $ % & ' ( ) * + , - . / : ; < = > ? are taken. Give other bytes as hex.", nameof(text));
                }
            }

            return bytes;
        }

        private static readonly RawDirectoryLayout s_rawLayout = new RawDirectoryLayout
        {
            NameLength = CbmDosFileSystem.RawNameLength,
            VolumeNameLength = CbmDosFileSystem.RawNameLength,
            VolumeIdLength = 2,
            PadByte = 0xA0,
            CharacterSet = "PETSCII",
            SeparatorTypeName = "DEL",
            Description = "Names are 16 PETSCII bytes padded with A0h (shifted space). A separator is a closed DEL entry with no data; the listing shows it as a line with its name and 0 blocks.",
            GlyphIndex = PetsciiToScreenCode(),
            GlyphWidth = 8,
            GlyphHeight = 8,
            CharacterRomSize = 4096,
            CharacterSets = new[]
            {
                new CharacterSetPlace { Offset = 0, Name = "upper case and graphics" },
                new CharacterSetPlace { Offset = 2048, Name = "lower and upper case" },
            },
            CharacterRomDescription = "The C64 character ROM, 4096 bytes (part 901225-01): two sets of 256 glyphs of 8 by 8 pixels; glyphs 80h to FFh of each set are the reversed characters.",
        };

        // The screen code the C64 draws each PETSCII byte with, by the table at
        // https://sta.c64.org/cbm64pettoscr.html (read 2026-11-23):
        //   00-1F +80h -> 80-9F    20-3F as is      40-5F -40h -> 00-1F    60-7F -20h -> 40-5F
        //   80-9F +40h -> C0-DF    A0-BF -40h -> 60-7F    C0-DF -80h -> 40-5F
        //   E0-FE -80h -> 60-7E    FF -> 5E
        // A screen code is the glyph's place in a character set of the ROM. Codes 80h and up are the
        // reversed glyphs, as the ROM holds them: they are not always an exact bit-flip of the plain
        // ones (in ROM 901225-01 the reversed @ differs from a flipped @ in row 5), so they are read
        // from the ROM, never computed.
        private static byte[] PetsciiToScreenCode()
        {
            byte[] map = new byte[256];
            for (int p = 0; p < 256; p++)
            {
                int s = p switch
                {
                    <= 0x1F => p + 0x80,
                    <= 0x3F => p,
                    <= 0x5F => p - 0x40,
                    <= 0x7F => p - 0x20,
                    <= 0x9F => p + 0x40,
                    <= 0xBF => p - 0x40,
                    <= 0xDF => p - 0x80,
                    <= 0xFE => p - 0x80,
                    _ => 0x5E,
                };
                map[p] = (byte)s;
            }

            return map;
        }

        /// <inheritdoc/>
        public RawDirectoryLayout RawLayout => s_rawLayout;

        /// <inheritdoc/>
        RawDirectoryEntry[] IRawDirectoryNames.ReadRawDirectory()
        {
            CbmRawDirectoryEntry[] raw = ReadRawDirectory();
            RawDirectoryEntry[] entries = new RawDirectoryEntry[raw.Length];
            for (int i = 0; i < raw.Length; i++)
            {
                int type = raw[i].TypeByte & 0x07;
                entries[i] = new RawDirectoryEntry
                {
                    Index = raw[i].Index,
                    TypeName = s_rawTypeNames[type],
                    Name = raw[i].Name,
                    Blocks = raw[i].Blocks,
                    IsSeparator = type == 0 && raw[i].StartTrack == 0 && raw[i].Blocks == 0,
                };
            }

            return entries;
        }

        /// <inheritdoc/>
        public void InsertSeparator(int position, ReadOnlySpan<byte> name) => InsertDelEntry(position, name);

        /// <inheritdoc/>
        public byte[] ReadRawVolumeName() => ReadRawDiskName();

        /// <inheritdoc/>
        public byte[] ReadRawVolumeId() => ReadRawDiskId();

        /// <inheritdoc/>
        public void WriteRawVolumeHeader(ReadOnlySpan<byte> name, ReadOnlySpan<byte> id) => WriteRawDiskHeader(name, id);

        // ===================================================================
        // BLOCK OPERATIONS - Delegate to Block Device
        // ===================================================================

        /// <summary>
        /// Reads one block (sector) of the image from the block device.
        /// </summary>
        /// <param name="address">
        /// The block to read.
        /// </param>
        /// <param name="buffer">
        /// Receives the block data.
        /// </param>
        /// <returns>
        /// The number of bytes read.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when no image is mounted.
        /// </exception>
        public int ReadBlock(BlockAddress address, Span<byte> buffer)
        {
            EnsureMounted();
            return _blockDevice!.ReadBlock(address, buffer);
        }

        /// <summary>
        /// Writes one block (sector) of the image through the block device.
        /// </summary>
        /// <param name="address">
        /// The block to write.
        /// </param>
        /// <param name="data">
        /// The block data.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when no image is mounted.
        /// </exception>
        public void WriteBlock(BlockAddress address, ReadOnlySpan<byte> data)
        {
            EnsureMounted();
            _blockDevice!.WriteBlock(address, data);
        }

        /// <summary>
        /// Gets the information of the block device the image is mounted on.
        /// </summary>
        /// <returns>
        /// The block device information; never <c>null</c> once mounted.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when no image is mounted.
        /// </exception>
        public BlockDeviceInfo? GetBlockDeviceInfo()
        {
            EnsureMounted();
            return _blockDevice!.GetBlockDeviceInfo();
        }

        // ===================================================================
        // LIFECYCLE
        // ===================================================================

        /// <summary>
        /// Releases the file system and disposes the block device.
        /// </summary>
        public void Dispose()
        {
            _filesystem = null;
            _blockDevice?.Dispose();
            _blockDevice = null;
        }

        private void EnsureMounted()
        {
            if (_blockDevice == null || _filesystem == null)
            {
                throw new InvalidOperationException("Disk image not mounted");
            }
        }
    }
}
