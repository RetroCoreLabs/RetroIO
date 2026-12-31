//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.IO;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.BlockDevices;
using RetroIO.Storage.Ndfs.BlockDevices;
using RetroIO.Storage.Ndfs.Elements;
using RetroIO.Storage.Ndfs.FileSystems;
using RetroIO.Storage.Ndfs.Structures;

namespace RetroIO.Storage.Ndfs.Drivers
{
    /// <summary>
    /// NDFS driver following the same pattern as CommodoreDiskDriver.
    /// Thin wrapper composing GenericBlockDevice + NdfsFileSystem.
    /// Implements IExtendedAttributeSupport for .xat (Extended Attribute) file support.
    /// </summary>
    public sealed class NdfsDriver : ISpaceReport, IFileSystemDriver, IExtendedAttributeSupport, IPropertyTextForm, IVolumeInfoProvider
    {
        private GenericBlockDevice? _blockDevice;
        private NdfsFileSystem? _filesystem;
        private BlockDeviceDescriptor? _descriptor;

        /// <summary>
        /// Gets the underlying NDFS filesystem for advanced operations.
        /// </summary>
        public INdfsFileSystem? GetFileSystem() => _filesystem;

        /// <summary>
        /// Gets the filesystem type identifier.
        /// </summary>
        /// <value>
        /// The type reported by the mounted filesystem, or <c>"NDFS"</c> when nothing is mounted.
        /// </value>
        public string FileSystemType => _filesystem?.FileSystemType ?? "NDFS";

        /// <inheritdoc/>
        /// <remarks>
        /// Pages of 2048 bytes, counted in the bit file over the window the allocator uses: from
        /// page 7 (the master block, its copy and the roots are before it) up to the capacity the
        /// directory declares, which can be less than the pack (36945 of 38400 pages on PACK-ONE).
        /// </remarks>
        public bool TryGetSpace(out long freeBytes, out long totalBytes)
        {
            freeBytes = 0;
            totalBytes = 0;
            if (_filesystem == null)
            {
                return false;
            }

            uint total = _filesystem.CountFilePages(out uint free);
            freeBytes = free * 2048L;
            totalBytes = total * 2048L;
            return true;
        }
        /// <summary>
        /// Gets the volume label of the mounted filesystem.
        /// </summary>
        /// <value>
        /// The label reported by the mounted filesystem, or an empty string when nothing is mounted.
        /// </value>
        public string VolumeLabel => _filesystem?.VolumeLabel ?? string.Empty;
        /// <summary>
        /// Gets the separator used between a file name and its type (extension).
        /// </summary>
        /// <value>
        /// The separator reported by the mounted filesystem, or <c>":"</c> when nothing is mounted.
        /// </value>
        public string ExtensionSeparator => _filesystem?.ExtensionSeparator ?? ":";

        /// <summary>
        /// Gets the capability flags of this driver, for runtime capability detection.
        /// </summary>
        /// <value>
        /// Read, ListDirectory, Subdirectories, FileTypes, BlockAllocationMap, VolumeLabel, BlockRead,
        /// Permissions, Quotas, Timestamps and ExtendedAttributes, plus Write, Delete, Rename, CreateDirectory, DeleteDirectory and BlockWrite when <see cref="CanWrite"/> is
        /// <c>true</c> (an image mounted read-write). A user cannot be renamed, so
        /// RenameDirectory is not included.
        /// </value>
        public DriverCapabilities Capabilities
        {
            get
            {
                DriverCapabilities caps =
                    DriverCapabilities.Read |
                    DriverCapabilities.ListDirectory |
                    DriverCapabilities.Subdirectories |
                    DriverCapabilities.FileTypes |
                    DriverCapabilities.BlockAllocationMap |
                    DriverCapabilities.VolumeLabel |
                    DriverCapabilities.BlockRead |
                    DriverCapabilities.Permissions |    // NDFS-specific: user-based permissions
                    DriverCapabilities.Quotas |         // NDFS-specific: user quotas
                    DriverCapabilities.Timestamps |
                    DriverCapabilities.ExtendedAttributes;

                if (CanWrite)
                {
                    caps |= DriverCapabilities.Write |          // WriteFile: real implementation (files <=1MB, Indexed allocation)
                            DriverCapabilities.Delete |         // DeleteFile: real implementation
                            DriverCapabilities.CreateDirectory | // CreateDirectory: real implementation (root path = create User)
                            DriverCapabilities.DeleteDirectory | // DeleteDirectory: a User without files
                            DriverCapabilities.Rename |          // RenameFile: files, not Users
                            DriverCapabilities.BlockWrite;
                }

                return caps;
            }
        }

        /// <summary>
        /// Gets what can be done in one folder. The first level holds users, which can be made and deleted; the files are inside a user,
        /// and a user holds no folders.
        /// </summary>
        /// <param name="path">
        /// The folder: <c>/</c> or a user.
        /// </param>
        /// <returns>
        /// The flags. Write is there on the first level too: such a file goes to the first user of the disk.
        /// </returns>
        public DriverCapabilities CapabilitiesAt(string path)
        {
            bool firstLevel = string.IsNullOrEmpty(path) || path.Trim('/').Length == 0;
            return Capabilities & ~(firstLevel
                ? DriverCapabilities.Delete | DriverCapabilities.Rename
                : DriverCapabilities.CreateDirectory | DriverCapabilities.DeleteDirectory);
        }

        /// <summary>
        /// Gets whether this driver supports read operations.
        /// </summary>
        /// <value>
        /// Always <c>true</c>.
        /// </value>
        public bool CanRead => true;
        /// <summary>
        /// Gets whether this driver supports write operations.
        /// </summary>
        /// <value>
        /// <c>true</c> when an image is mounted read-write; <c>false</c> before mount and on a read-only mount.
        /// </value>
        public bool CanWrite => _blockDevice != null && !_blockDevice.IsReadOnly; // Write support: files <=1MB, uses Indexed allocation
        /// <summary>
        /// Gets whether this driver supports block-level access.
        /// </summary>
        /// <value>
        /// Always <c>true</c>.
        /// </value>
        public bool HasBlockAccess => true;

        /// <summary>
        /// Mounts an NDFS filesystem from the provided stream.
        /// </summary>
        /// <remarks>
        /// Builds an NDFS block device descriptor from the stream length, mounts a block device on the
        /// stream, and initializes an <see cref="NdfsFileSystem"/> on that block device. Errors from the
        /// block device or the filesystem pass through to the caller.
        /// </remarks>
        /// <param name="imageStream">
        /// The stream containing the filesystem image.
        /// </param>
        /// <param name="readOnly">
        /// <c>true</c> to mount the block device read-only.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="imageStream"/> is null.
        /// </exception>
        public void Mount(Stream imageStream, bool readOnly)
        {
            if (imageStream == null)
                throw new ArgumentNullException(nameof(imageStream));

            // 1. Create descriptor for NDFS
            _descriptor = NdfsBlockDeviceDescriptor.Create(imageStream.Length);

            // 2. Mount block device using existing GenericBlockDevice
            _blockDevice = new GenericBlockDevice(_descriptor);
            _blockDevice.Mount(imageStream, readOnly);

            // 3. Mount filesystem
            _filesystem = new NdfsFileSystem();
            _filesystem.Initialize(_blockDevice);
        }

        /// <summary>
        /// Reads an entire file from the mounted filesystem.
        /// </summary>
        /// <remarks>
        /// The call is passed to the mounted filesystem; its errors pass through to the caller.
        /// </remarks>
        /// <param name="path">
        /// The filesystem path of the file.
        /// </param>
        /// <returns>
        /// The file contents.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the driver is not mounted.
        /// </exception>
        public byte[] ReadFile(string path)
        {
            EnsureMounted();
            return _filesystem!.ReadFile(path);
        }

        /// <summary>
        /// Writes data to a file in the mounted filesystem.
        /// </summary>
        /// <remarks>
        /// The call is passed to the mounted filesystem; its errors pass through to the caller.
        /// </remarks>
        /// <param name="path">
        /// The filesystem path of the file.
        /// </param>
        /// <param name="data">
        /// The data to write.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the driver is not mounted.
        /// </exception>
        public void WriteFile(string path, byte[] data)
        {
            EnsureMounted();
            _filesystem!.WriteFile(path, data);
        }

        /// <summary>
        /// Deletes a file from the mounted filesystem.
        /// </summary>
        /// <remarks>
        /// The call is passed to the mounted filesystem; its errors pass through to the caller.
        /// </remarks>
        /// <param name="path">
        /// The filesystem path of the file.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the driver is not mounted.
        /// </exception>
        public void DeleteFile(string path)
        {
            EnsureMounted();
            _filesystem!.DeleteFile(path);
        }

        /// <summary>
        /// Renames a file of a user.
        /// </summary>
        /// <param name="oldPath">
        /// The full path, such as <c>/ALICE/REPORT:TEXT</c>.
        /// </param>
        /// <param name="newPath">
        /// The full new path, in the same user.
        /// </param>
        /// <exception cref="FileNotFoundException">
        /// Thrown when there is no such file.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the user already has a file with the new name and type.
        /// </exception>
        /// <exception cref="NotSupportedException">
        /// Thrown for a user, for a new path in another user, and for a file kept in several versions.
        /// </exception>
        public void RenameFile(string oldPath, string newPath)
        {
            EnsureMounted();
            _filesystem!.Rename(oldPath, newPath);
        }

        // NDFS has no nested directories: a root-level "directory" is a User. NdfsFileSystem
        // interprets a path like "/ALICE" as "create user ALICE" with 0 reserved pages (as SINTRAN's CREATE-USER).
        /// <summary>
        /// Creates a user. NDFS has no nested directories, so a root-level path such as <c>/ALICE</c> is passed to the file system, which creates a user with 0 reserved pages, as SINTRAN's CREATE-USER does.
        /// </summary>
        /// <param name="path">
        /// The root-level path whose last part is the new user name.
        /// </param>
        public void CreateDirectory(string path)
        {
            EnsureMounted();
            _filesystem!.CreateDirectory(path);
        }

        /// <summary>
        /// Deletes a user that has no files, the opposite of <see cref="CreateDirectory"/>.
        /// </summary>
        /// <param name="path">
        /// The root-level path whose last part is the user name.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the user still has files, or the image is mounted read-only.
        /// </exception>
        /// <exception cref="DirectoryNotFoundException">
        /// Thrown when the user does not exist.
        /// </exception>
        public void DeleteDirectory(string path)
        {
            EnsureMounted();
            _filesystem!.DeleteDirectory(path);
        }

        /// <summary>
        /// Lists the contents of a directory in the mounted filesystem.
        /// </summary>
        /// <remarks>
        /// The call is passed to the mounted filesystem; its errors pass through to the caller.
        /// </remarks>
        /// <param name="path">
        /// The directory path.
        /// </param>
        /// <returns>
        /// The directory entries.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the driver is not mounted.
        /// </exception>
        public DirectoryEntry[] ListDirectory(string path)
        {
            EnsureMounted();
            return _filesystem!.ListDirectory(path);
        }

        /// <summary>
        /// Gets metadata about a file or directory in the mounted filesystem.
        /// </summary>
        /// <param name="path">
        /// The path of the file or directory.
        /// </param>
        /// <returns>
        /// The metadata returned by the mounted filesystem, or <c>null</c> when it returns none.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the driver is not mounted.
        /// </exception>
        public FileMetadata? GetMetadata(string path)
        {
            EnsureMounted();
            return _filesystem!.GetMetadata(path);
        }

        /// <summary>
        /// Reads a block of data at the specified address from the mounted block device.
        /// </summary>
        /// <remarks>
        /// The call is passed to the block device; its errors pass through to the caller.
        /// </remarks>
        /// <param name="address">
        /// The block address.
        /// </param>
        /// <param name="buffer">
        /// The buffer that receives the block data.
        /// </param>
        /// <returns>
        /// The number of bytes read, as returned by the block device.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the driver is not mounted.
        /// </exception>
        public int ReadBlock(BlockAddress address, Span<byte> buffer)
        {
            EnsureMounted();
            return _blockDevice!.ReadBlock(address, buffer);
        }

        /// <summary>
        /// Writes a block of data at the specified address on the mounted block device.
        /// </summary>
        /// <remarks>
        /// The call is passed to the block device; its errors pass through to the caller.
        /// </remarks>
        /// <param name="address">
        /// The block address.
        /// </param>
        /// <param name="data">
        /// The data to write.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the driver is not mounted.
        /// </exception>
        public void WriteBlock(BlockAddress address, ReadOnlySpan<byte> data)
        {
            EnsureMounted();
            _blockDevice!.WriteBlock(address, data);
            _blockDevice!.Flush();
        }

        /// <summary>
        /// Gets information about the mounted block device.
        /// </summary>
        /// <returns>
        /// The information returned by the block device.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the driver is not mounted.
        /// </exception>
        public BlockDeviceInfo? GetBlockDeviceInfo()
        {
            EnsureMounted();
            return _blockDevice!.GetBlockDeviceInfo();
        }

        /// <summary>
        /// Gets the filesystem capabilities: extended attribute support and the property keys.
        /// </summary>
        /// <remarks>
        /// Does not need a mounted image; the answer is fixed.
        /// </remarks>
        /// <returns>
        /// A new capabilities object with extended attributes supported, the real property-bag keys
        /// and the keys a write puts back.
        /// </returns>
        public FileSystemCapabilities GetCapabilities()
        {
            // The real keys of the property bag (NdfsPropertyBagKeys), as the serializer writes them.
            return new FileSystemCapabilities
            {
                SupportsExtendedAttributes = true,
                SupportedPropertyKeys = (string[])PropertyBags.NdfsPropertyBagSerializer.FileKeys.Clone(),
                WritablePropertyKeys = (string[])PropertyBags.NdfsPropertyBagSerializer.PortableKeys.Clone(),
                PropertyDescriptions = PropertyBags.NdfsPropertyBagSerializer.FileDescriptions,
                // SINTRAN keeps text with even parity in bit 7; a copy can take it off and put it back.
                TextParityKey = PropertyBags.NdfsPropertyBagKeys.Parity,
            };
        }

        /// <summary>
        /// Gives the form a person reads: a date for the packed ND date words, and SINTRAN's
        /// PUBLIC,FRIEND,OWN letters for the access.
        /// </summary>
        /// <param name="key">
        /// The property key.
        /// </param>
        /// <param name="properties">
        /// The file's stored properties.
        /// </param>
        /// <returns>
        /// The text, or null for a key shown as stored.
        /// </returns>
        public string? PropertyText(string key, IDictionary<string, object> properties)
        {
            if (key == PropertyBags.NdfsPropertyBagKeys.AccessPermissionString)
            {
                return ExtendedAttributeValues.TryGetLong(properties, PropertyBags.NdfsPropertyBagKeys.AccessBits, out long bits)
                    ? Security.SintranAccessForm.FormatAccessTriple((ushort)bits)
                    : null;
            }

            if (System.Array.IndexOf(PropertyBags.NdfsPropertyBagSerializer.DateKeys, key) >= 0
                && ExtendedAttributeValues.TryGetLong(properties, key, out long raw))
            {
                if (raw == 0)
                {
                    return string.Empty;
                }

                // A word that is not a date this form can give back exactly (a month 13, an hour 24)
                // is shown as its number, so a copy that takes the text back keeps the word unchanged.
                System.DateTime? date = NdDateTime.FromNdDate((uint)raw);
                return date != null && NdDateTime.ToNdDate(date.Value) == (uint)raw
                    ? OptionDescription.ToText(date.Value)
                    : OptionDescription.ToText(raw);
            }

            return null;
        }

        /// <summary>
        /// Changes a file's properties in place: the access, in its object entry, given as SINTRAN
        /// letters (PUBLIC,FRIEND,OWN; an empty field keeps that group).
        /// </summary>
        /// <param name="path">
        /// <c>USER/NAME:TYPE</c>.
        /// </param>
        /// <param name="changes">
        /// The new values by key; only the access letters can be changed.
        /// </param>
        /// <exception cref="FileNotFoundException">
        /// Thrown when there is no such file.
        /// </exception>
        public void SetFileProperties(string path, IReadOnlyDictionary<string, object> changes)
        {
            NdfsFileSystem fs = _filesystem ?? throw new System.InvalidOperationException("No image is mounted.");
            ExtendedAttributeValues.CheckChanges(GetCapabilities(), changes);
            Dictionary<string, object> given = new Dictionary<string, object>(System.StringComparer.Ordinal);
            using (IEnumerator<KeyValuePair<string, object>> e = changes.GetEnumerator())
            {
                while (e.MoveNext())
                {
                    given[e.Current.Key] = e.Current.Value;
                }
            }

            if (ExtendedAttributeValues.TryGetString(given, PropertyBags.NdfsPropertyBagKeys.AccessPermissionString, out string triple))
            {
                // An empty field keeps that group of the file's own access, as @SET-FILE-ACCESS does.
                fs.SetFileAccess(path, Security.SintranAccessForm.ApplyAccessTriple(fs.GetFileAccess(path), triple));
            }
        }

        /// <summary>
        /// Gets the properties (metadata) of a file without reading its contents.
        /// </summary>
        /// <param name="path">
        /// The filesystem path of the file.
        /// </param>
        /// <returns>
        /// The property bag returned by the mounted filesystem, or <c>null</c> when it returns none.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the driver is not mounted.
        /// </exception>
        public System.Collections.Generic.IDictionary<string, object>? GetFileProperties(string path)
        {
            EnsureMounted();
            return _filesystem!.GetFileProperties(path);
        }

        /// <summary>
        /// Writes a file together with its extended properties (metadata).
        /// </summary>
        /// <remarks>
        /// The call is passed to the mounted filesystem; its errors pass through to the caller.
        /// </remarks>
        /// <param name="path">
        /// The filesystem path of the file.
        /// </param>
        /// <param name="data">
        /// The file data.
        /// </param>
        /// <param name="propertyBag">
        /// The extended properties to apply.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the driver is not mounted.
        /// </exception>
        public void WriteFileWithProperties(string path, byte[] data, System.Collections.Generic.IDictionary<string, object> propertyBag)
        {
            EnsureMounted();
            _filesystem!.WriteFileWithProperties(path, data, StoredForm(propertyBag));
        }

        /// <summary>
        /// Turns the form <see cref="PropertyText"/> gives back into the stored words: a date key as
        /// text (empty for not set) or as its number, the access word as its number.
        /// </summary>
        /// <remarks>
        /// A copy from another disk or from a side file through a file source carries the text form,
        /// so a write must take it. The access letters are not used on a write: the access word holds
        /// the same thing exactly.
        /// </remarks>
        /// <param name="bag">
        /// The properties given with the write.
        /// </param>
        /// <returns>
        /// A copy with the date keys and the access word as stored numbers.
        /// </returns>
        /// <exception cref="System.ArgumentException">
        /// Thrown when a date is neither a number nor a date in <see cref="OptionDescription.DateFormat"/>.
        /// </exception>
        private static System.Collections.Generic.IDictionary<string, object> StoredForm(System.Collections.Generic.IDictionary<string, object> bag)
        {
            if (bag == null)
            {
                return bag!;
            }

            Dictionary<string, object> stored = new Dictionary<string, object>(bag, System.StringComparer.Ordinal);
            stored.Remove(PropertyBags.NdfsPropertyBagKeys.AccessPermissionString);
            string[] dates = PropertyBags.NdfsPropertyBagSerializer.DateKeys;
            for (int i = 0; i < dates.Length; i++)
            {
                if (stored.TryGetValue(dates[i], out object? value) && value is string text)
                {
                    stored[dates[i]] = DateWord(dates[i], text);
                }
            }

            if (stored.TryGetValue(PropertyBags.NdfsPropertyBagKeys.AccessBits, out object? access) && access is string accessText)
            {
                if (!uint.TryParse(accessText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out uint word) || word > 0xFFFF)
                {
                    throw new System.ArgumentException("The access word " + accessText + " is not a number from 0 to 65535.");
                }

                stored[PropertyBags.NdfsPropertyBagKeys.AccessBits] = word;
            }

            return stored;
        }

        private static uint DateWord(string key, string text)
        {
            if (text.Length == 0)
            {
                return 0;
            }

            if (uint.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out uint raw))
            {
                return raw;
            }

            if (System.DateTime.TryParseExact(text, OptionDescription.DateFormat, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out System.DateTime date))
            {
                return NdDateTime.ToNdDate(date);
            }

            throw new System.ArgumentException("The " + key + " value " + text + " is neither a date written " + OptionDescription.DateFormat + " nor a stored date word.");
        }

        /// <summary>
        /// Reads a file together with its extended properties (metadata).
        /// </summary>
        /// <remarks>
        /// The call is passed to the mounted filesystem; its errors pass through to the caller.
        /// </remarks>
        /// <param name="path">
        /// The filesystem path of the file.
        /// </param>
        /// <param name="propertyBag">
        /// The dictionary that receives the file properties.
        /// </param>
        /// <returns>
        /// The file contents.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the driver is not mounted.
        /// </exception>
        public byte[] ReadFileWithProperties(string path, System.Collections.Generic.IDictionary<string, object> propertyBag)
        {
            EnsureMounted();
            return _filesystem!.ReadFileWithProperties(path, propertyBag);
        }

        /// <summary>
        /// Gets the extended NDFS-specific API for legacy applications.
        /// </summary>
        public INdfsFileSystem? GetExtendedApi()
        {
            return _filesystem as INdfsFileSystem;
        }

        private void EnsureMounted()
        {
            if (_blockDevice == null || _filesystem == null)
                throw new InvalidOperationException("Driver not mounted");
        }

        // ===================================================================
        // VOLUME INFO PROVIDER
        // ===================================================================

        /// <summary>
        /// Describes the mounted NDFS volume for the generic disk-info window.
        ///
        /// This is deliberately READ-ONLY and a subset of what NdfsDiskInfoWindow shows: that
        /// window stays the primary NDFS screen because it can also rename the volume, clear
        /// the entered flag and edit the SINTRAN initial-command buffer. This exists so that
        /// generic callers (the shared disk-info window, scripting, reports) get real NDFS
        /// detail instead of the bare IFileSystemDriver fallback.
        /// </summary>
        public VolumeInfo? GetVolumeInfo()
        {
            if (_blockDevice == null || _filesystem == null)
            {
                return null;
            }

            MasterBlock master;
            try
            {
                master = _filesystem.GetMasterBlock();
            }
            catch
            {
                // An unreadable master block is not fatal here - let the caller fall back.
                return null;
            }

            var info = new VolumeInfo
            {
                FileSystemType = FileSystemType,
                VolumeLabel = VolumeLabel,
                IsReadOnly = _blockDevice.IsReadOnly
            };

            // -- Volume -------------------------------------------------------------------
            var volume = info.AddSection("Volume", "\U0001F4C0");
            volume.Add("Directory name", string.IsNullOrEmpty(master.DirectoryName) ? "(unnamed)" : master.DirectoryName);
            volume.Add("Image size", $"{master.ImageSize:N0} pages");
            volume.Add("Directory size", $"{master.DirectorySize:N0} pages");
            volume.Add("Unreserved pages", $"{master.UnreservedPages:N0}");
            volume.Add("Boot format", master.BootFormat.ToString());
            volume.Add("Entered", master.IsDirectoryEntered ? "Yes" : "No",
                $"flag word 0x{master.ExtFlagWord:X4}");

            // -- Extended info ------------------------------------------------------------
            var ext = info.AddSection("Extended Info", "\U0001F5A5");
            ext.Add("Checksum state", master.ChecksumState.ToString(),
                $"stored 0x{master.ExtCheckSum:X4}, computed 0x{master.ExtCalculatedChecksum:X4}");
            ext.Add("Owning system number", master.ExtLastSystemNumber.ToString());
            ext.Add("Pages available", $"{master.ExtPagesAvailable:N0}");
            ext.Add("FLOMON signature", master.HasFlomon ? "Present (floppy)" : "Absent");

            // -- SINTRAN CPU identity -------------------------------------------------------
            // Only a SINTRAN system pack has it (symbol lists, RT-loader name records, a segment
            // table); a data pack or a floppy simply has no section.
            try
            {
                SintranCpuIdentityInfo id = _filesystem.ReadSintranCpuIdentity();
                var cpu = info.AddSection("SINTRAN CPU identity", "\U0001F5A7");
                cpu.Add("SINTRAN version", id.Version.ToString(), $"INIBU {Convert.ToString(id.Symbols.Inibu, 8)}B");
                for (int i = 0; i < id.Copies.Count; i++)
                {
                    SintranDpitCopy c = id.Copies[i];
                    string where = c.Present
                        ? $"segment {Convert.ToString(c.SegmentNumber, 8)}B, segment file {c.SegmentFile}, {c.FilePath}, page {c.Madr}"
                        : $"segment {Convert.ToString(c.SegmentNumber, 8)}B not usable";
                    cpu.Add($"CPU number ({c.Role} copy)", c.Sysno < 0 ? "-" : c.Sysno.ToString(), where);
                    cpu.Add($"FCPUN ({c.Role} copy)", c.Fcpun < 0 ? "-" : c.Fcpun.ToString());
                    cpu.Add($"CPU type ({c.Role} copy)", c.CpuType < 0 ? "-" : c.CpuType.ToString());
                    cpu.Add($"Patch level ({c.Role} copy)", c.Revle < 0 ? "-" : Convert.ToString(c.Revle, 8) + "B");
                }
                cpu.Add("33CPN / 33CPU", $"{id.Symbols.Cpn33} / {id.Symbols.Cpu33}", "the generation's CPU number and type");
            }
            catch (SintranCpuIdentityException)
            {
                // Not a SINTRAN system pack, or one this reader cannot address: no section.
            }
            catch (IOException)
            {
                // A file named by the pack could not be read; the rest of the volume info still stands.
            }

            // -- Users --------------------------------------------------------------------
            try
            {
                IReadOnlyList<UserEntry> users = _filesystem.GetUsers();
                var userSection = info.AddSection("Users", "\U0001F465");
                userSection.Add("User count", users.Count.ToString());

                for (int i = 0; i < users.Count; i++)
                {
                    UserEntry u = users[i];
                    userSection.Add(
                        string.IsNullOrEmpty(u.UserName) ? $"#{i}" : u.UserName,
                        $"{u.PagesUsed:N0} used / {u.PagesReserved:N0} reserved");
                }
            }
            catch
            {
                // A volume with an unreadable user file still has useful volume info.
            }

            // -- Allocation map -----------------------------------------------------------
            // One unit per device page, straight from the bitmap. Pages above the declared
            // capacity are marked Beyond rather than Free: the bitmap can describe more pages
            // than the media actually has, and showing those as allocatable would be a lie.
            try
            {
                // Prefer the master block's own page count, but fall back to the device size when
                // the field is unset. ImageSize is genuinely 0 on some images (hand-built packs
                // and our own synthetic test images never populate it), and the block device is
                // already measured in NDFS pages - NdfsBlockDeviceDescriptor sets BlockSize to
                // NDFS_PAGE_SIZE - so TotalBlocks is directly comparable, not a sector count.
                uint totalPages = master.ImageSize > 0 ? master.ImageSize : _blockDevice.TotalBlocks;

                if (totalPages > 0 && totalPages <= 4_000_000)
                {
                    uint ceiling = master.ExtPagesAvailable;
                    var units = new VolumeAllocationState[totalPages];

                    for (uint page = 0; page < totalPages; page++)
                    {
                        bool used = _filesystem.IsBlockUsed(page);

                        if (used)
                        {
                            units[page] = VolumeAllocationState.Used;
                        }
                        else if (ceiling > 0 && page >= ceiling)
                        {
                            units[page] = VolumeAllocationState.Beyond;
                        }
                        else
                        {
                            units[page] = VolumeAllocationState.Free;
                        }
                    }

                    info.AllocationMap = new VolumeAllocationMap
                    {
                        Units = units,
                        UnitName = "page",
                        UnitSizeBytes = 2048   // NDFS pages are 2048 bytes, not 512-byte sectors
                    };
                }
            }
            catch
            {
                // No allocation map is better than a wrong one.
            }

            return info;
        }

        /// <summary>
        /// Disposes the mounted filesystem and block device, if any.
        /// </summary>
        public void Dispose()
        {
            _filesystem?.Dispose();
            _blockDevice?.Dispose();
        }
    }
}
