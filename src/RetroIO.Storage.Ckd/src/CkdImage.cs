//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using RetroIO.Storage.Compression;

namespace RetroIO.Storage.Ckd
{
    /// <summary>
    /// How the tracks are stored in the image file.
    /// </summary>
    public enum CkdImageFormat
    {
        /// <summary>
        /// "CKD_P370": every track in a fixed slot, one after the other, uncompressed.
        /// </summary>
        Plain,

        /// <summary>
        /// "CKD_C370": tracks found through two lookup tables, each track optionally compressed (CCKD).
        /// </summary>
        Compressed,
    }

    /// <summary>
    /// Compression of one track in a compressed image (low 2 bits of the track header byte 0).
    /// </summary>
    public enum CkdCompression : byte
    {
        /// <summary>
        /// Stored as it is.
        /// </summary>
        None = 0,

        /// <summary>
        /// zlib stream (RFC 1950) after the 5-byte track header.
        /// </summary>
        Zlib = 1,

        /// <summary>
        /// bzip2 stream after the 5-byte track header. Read with RetroIO's own decoder; writing it is not supported.
        /// </summary>
        Bzip2 = 2,
    }

    /// <summary>
    /// An IBM count-key-data disk image file: plain ("CKD_P370") or compressed ("CKD_C370", CCKD),
    /// read and written a whole track at a time, with record helpers on top.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The file format is the one the public MVS 3.8J distributions (TK4-, TK5) ship their volumes
    /// in. Source: the published format description "Compressed CKD/FBA DASD image files"
    /// (cckddasd.html), read as a specification, plus the published header layouts, read the same
    /// way. Offsets below are the
    /// ones in that description.
    /// </para>
    /// <para>
    /// Device header, file offset 0, 512 bytes:
    /// 0 id (8 ASCII, "CKD_P370" / "CKD_C370"), 8 heads (u32 little-endian), 12 track slot size
    /// (u32 little-endian), 16 low byte of the device type, 17 file sequence (0 = only file),
    /// 18 highest cylinder in this file (u16 little-endian, 0 for the only/last file),
    /// 20 serial (12 ASCII), 32..511 reserved.
    /// </para>
    /// <para>
    /// Plain image: track n (n = cylinder * heads + head) at 512 + n * track slot size.
    /// </para>
    /// <para>
    /// Compressed image: a second 512-byte header at 512 (all numbers little-endian):
    /// 0 version/release/modification (3 bytes), 3 options, 4 number of L1 entries, 8 number of L2
    /// entries per table (256), 12 file size, 16 bytes in use, 20 first free space, 24 total free,
    /// 28 largest free, 32 number of free spaces, 36 free space inside used areas, 40 cylinders,
    /// 44 null track format, 45 compression, 46 compression parameter. The L1 table (u32 file
    /// offsets of L2 tables, 0 = all tracks null) follows at 1024. An L2 table is 256 entries of
    /// (u32 offset, u16 length, u16 size); offset 0 means a null track of the format named by the
    /// length. A stored track is the 5-byte header, byte 0 holding the compression, then the rest
    /// of the track, compressed or not.
    /// </para>
    /// <para>
    /// Not supported, each with a <see cref="NotSupportedException"/>: 64-bit images ("CKD_P064",
    /// "CKD_C064"), shadow files ("CKD_S370"/"CKD_S064"), images split over several files, FBA
    /// images, compressed images written in big-endian order (option bit 0x02), and WRITING bzip2
    /// tracks (bzip2 tracks are read, with <see cref="Bzip2Decoder"/>; a track this package writes is
    /// zlib-compressed or stored as it is).
    /// </para>
    /// </remarks>
    public sealed class CkdImage : IDisposable
    {
        private readonly FileStream _file;
        private readonly bool _writable;
        private readonly CkdDeviceGeometry _device;
        private readonly CkdImageFormat _format;
        private readonly int _heads;
        private readonly int _trackSize;
        private readonly int _cylinders;
        private readonly string _serial;
        private readonly string _path;

        // Compressed image state.
        private readonly byte[]? _compressedHeader;
        private readonly uint[]? _l1;
        private readonly List<FreeBlock>? _free;
        private CkdCompression _writeCompression;
        private bool _dirty;
        private bool _disposed;

        /// <summary>
        /// Size of the device header and of the compressed header.
        /// </summary>
        public const int HeaderSize = 512;

        /// <summary>
        /// File offset of the L1 table in a compressed image.
        /// </summary>
        public const int L1Offset = 1024;

        /// <summary>
        /// How long <see cref="Open"/> keeps trying when another program has the file open, in milliseconds.
        /// </summary>
        public const int InUseWaitMilliseconds = 2000;

        /// <summary>
        /// The pause between two tries of an open that found the file in use, in milliseconds.
        /// </summary>
        private const int InUseRetryMilliseconds = 20;

        private const int L2Entries = 256;
        private const int L2EntrySize = 8;
        private const int L2TableSize = L2Entries * L2EntrySize;
        private const uint NoTable = 0xFFFFFFFF;

        // Compressed header field offsets (format description, CCKD_DEVHDR).
        private const int ChOptions = 3;
        private const int ChNumL1 = 4;
        private const int ChNumL2 = 8;
        private const int ChSize = 12;
        private const int ChUsed = 16;
        private const int ChFreeOffset = 20;
        private const int ChFreeTotal = 24;
        private const int ChFreeLargest = 28;
        private const int ChFreeNumber = 32;
        private const int ChFreeImbedded = 36;
        private const int ChCylinders = 40;
        private const int ChNullFormat = 44;
        private const int ChCompression = 45;
        private const int ChCompressionParameter = 46;

        private const byte OptionBigEndian = 0x02;
        private const byte OptionOpenedReadWrite = 0x40;

        // Tracks shorter than this are stored uncompressed (format description, "CCKD_COMPRESS_MIN").
        private const int CompressMinimum = 512;

        // Smallest piece of free space worth keeping when a free area is split (format description: minimum free size 96).
        private const int FreeMinimum = 96;

        private const int NullTrackFormat2RecordLength = 4096;

        private CkdImage(string path, FileStream file, bool writable, CkdDeviceGeometry device, CkdImageFormat format,
                         int heads, int trackSize, int cylinders, string serial, byte[]? compressedHeader, uint[]? l1, List<FreeBlock>? free)
        {
            _path = path;
            _file = file;
            _writable = writable;
            _device = device;
            _format = format;
            _heads = heads;
            _trackSize = trackSize;
            _cylinders = cylinders;
            _serial = serial;
            _compressedHeader = compressedHeader;
            _l1 = l1;
            _free = free;
            _writeCompression = compressedHeader == null ? CkdCompression.None : (CkdCompression)(compressedHeader[ChCompression] & 3);
            if (_writeCompression == CkdCompression.Bzip2)
            {
                // Writes need a method we have; zlib is the default the image tools use.
                _writeCompression = CkdCompression.Zlib;
            }
        }

        /// <summary>
        /// Path of the image file.
        /// </summary>
        public string Path => _path;

        /// <summary>
        /// Plain or compressed.
        /// </summary>
        public CkdImageFormat Format => _format;

        /// <summary>
        /// Device model (first model of the type named in the header).
        /// </summary>
        public CkdDeviceGeometry Device => _device;

        /// <summary>
        /// Device type, for example 0x3390.
        /// </summary>
        public ushort DeviceType => _device.DeviceType;

        /// <summary>
        /// Heads (tracks per cylinder), from the header.
        /// </summary>
        public int Heads => _heads;

        /// <summary>
        /// Cylinders the image holds (from the compressed header, or the plain file length).
        /// </summary>
        public int Cylinders => _cylinders;

        /// <summary>
        /// Number of tracks in the image.
        /// </summary>
        public int TrackCount => _cylinders * _heads;

        /// <summary>
        /// Size of one track slot in bytes; a buffer for <see cref="ReadTrack(int, int, Span{byte})"/> must be at least this long.
        /// </summary>
        public int TrackSize => _trackSize;

        /// <summary>
        /// Serial number from the device header (ASCII, trailing spaces and zeros removed).
        /// </summary>
        public string Serial => _serial;

        /// <summary>
        /// True when the image was opened for writing.
        /// </summary>
        public bool IsWritable => _writable;

        /// <summary>
        /// Compression used for tracks written from now on (compressed images only). Starts as the
        /// image header's setting; <see cref="CkdCompression.Bzip2"/> is refused.
        /// </summary>
        public CkdCompression WriteCompression
        {
            get => _writeCompression;
            set
            {
                if (value == CkdCompression.Bzip2)
                {
                    throw new NotSupportedException("Writing bzip2-compressed CKD tracks is not supported; use Zlib or None.");
                }
                if (value != CkdCompression.None && value != CkdCompression.Zlib)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }
                _writeCompression = value;
            }
        }

        /// <summary>
        /// Null track format from the compressed header (0 = HA R0 EOF, 1 = HA R0, 2 = 12 empty 4K records); 0 for plain images.
        /// </summary>
        public int NullTrackFormat => _compressedHeader == null ? 0 : _compressedHeader[ChNullFormat];

        /// <summary>
        /// Opens an existing image.
        /// </summary>
        /// <param name="path">
        /// Image file.
        /// </param>
        /// <param name="writable">
        /// True to allow <see cref="WriteTrack"/>; the file is then opened without sharing.
        /// </param>
        /// <returns>
        /// The open image.
        /// </returns>
        /// <exception cref="NotSupportedException">
        /// A variant this package does not handle (see the class remarks).
        /// </exception>
        /// <exception cref="InvalidDataException">
        /// The file is not a well-formed CKD image.
        /// </exception>
        public static CkdImage Open(string path, bool writable = false)
        {
            ArgumentNullException.ThrowIfNull(path);
            FileStream file = OpenFile(path, writable);
            try
            {
                return OpenStream(path, file, writable);
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Creates a new image with every track empty (home address, R0, and an end-of-file record
        /// R1 with no key and no data - null track format 0). No volume label is written.
        /// </summary>
        /// <param name="path">
        /// File to create; must not exist.
        /// </param>
        /// <param name="device">
        /// Device model.
        /// </param>
        /// <param name="format">
        /// Plain or compressed.
        /// </param>
        /// <param name="cylinders">
        /// Cylinders, or 0 for the model's <see cref="CkdDeviceGeometry.Cylinders"/>.
        /// </param>
        /// <param name="compression">
        /// Compression for tracks written later (compressed images).
        /// </param>
        /// <param name="serial">
        /// Up to 12 ASCII characters for the header serial; null for one made of the current time.
        /// </param>
        /// <returns>
        /// The new image, open for writing.
        /// </returns>
        public static CkdImage Create(string path, CkdDeviceGeometry device, CkdImageFormat format, int cylinders = 0,
                                      CkdCompression compression = CkdCompression.Zlib, string? serial = null)
        {
            ArgumentNullException.ThrowIfNull(path);
            ArgumentNullException.ThrowIfNull(device);
            if (compression == CkdCompression.Bzip2)
            {
                throw new NotSupportedException("Writing bzip2-compressed CKD tracks is not supported; use Zlib or None.");
            }
            if (cylinders <= 0)
            {
                cylinders = device.Cylinders;
            }
            if (cylinders > 65536)
            {
                throw new ArgumentOutOfRangeException(nameof(cylinders), "A CKD cylinder number is 16 bits.");
            }
            string serialText = serial ?? DateTime.UtcNow.Ticks.ToString("D12", System.Globalization.CultureInfo.InvariantCulture).Substring(0, 12);
            if (serialText.Length > 12)
            {
                throw new ArgumentException("Serial is at most 12 characters.", nameof(serial));
            }

            byte[] header = new byte[HeaderSize];
            Encoding.ASCII.GetBytes(format == CkdImageFormat.Plain ? "CKD_P370" : "CKD_C370", header.AsSpan(0, 8));
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), (uint)device.Heads);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), (uint)device.ImageTrackSize);
            header[16] = device.DeviceTypeLowByte;
            header[17] = 0; // only file
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(18), 0);
            Encoding.ASCII.GetBytes(serialText, header.AsSpan(20, 12));

            using (FileStream file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(header);
                int tracks = cylinders * device.Heads;
                if (format == CkdImageFormat.Plain)
                {
                    byte[] slot = new byte[device.ImageTrackSize];
                    for (int t = 0; t < tracks; t++)
                    {
                        Array.Clear(slot);
                        BuildNullTrack(slot, t / device.Heads, t % device.Heads, 0);
                        file.Write(slot);
                    }
                }
                else
                {
                    int numL1 = (tracks + L2Entries - 1) / L2Entries;
                    byte[] ch = new byte[HeaderSize];
                    ch[0] = 0; // version 0, release 3, modification 1 (format description CCKD_VERSION/RELEASE/MODLVL)
                    ch[1] = 3;
                    ch[2] = 1;
                    ch[ChOptions] = 0; // little-endian, closed cleanly
                    uint size = (uint)(L1Offset + numL1 * 4);
                    BinaryPrimitives.WriteInt32LittleEndian(ch.AsSpan(ChNumL1), numL1);
                    BinaryPrimitives.WriteInt32LittleEndian(ch.AsSpan(ChNumL2), L2Entries);
                    BinaryPrimitives.WriteUInt32LittleEndian(ch.AsSpan(ChSize), size);
                    BinaryPrimitives.WriteUInt32LittleEndian(ch.AsSpan(ChUsed), size);
                    BinaryPrimitives.WriteUInt32LittleEndian(ch.AsSpan(ChCylinders), (uint)cylinders);
                    ch[ChNullFormat] = 0;
                    ch[ChCompression] = (byte)compression;
                    BinaryPrimitives.WriteInt16LittleEndian(ch.AsSpan(ChCompressionParameter), -1);
                    file.Write(ch);
                    // L1 all zero: every track is a null track until written.
                    file.Write(new byte[numL1 * 4]);
                }
            }
            CkdImage image = Open(path, writable: true);
            if (image._format == CkdImageFormat.Compressed)
            {
                image._writeCompression = compression;
            }
            return image;
        }

        /// <summary>
        /// Reads one track into a buffer.
        /// </summary>
        /// <param name="cylinder">
        /// Cylinder.
        /// </param>
        /// <param name="head">
        /// Head.
        /// </param>
        /// <param name="buffer">
        /// At least <see cref="TrackSize"/> bytes.
        /// </param>
        /// <returns>
        /// Used length of the track image (header to end-of-track marker, inclusive).
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// The stored track is damaged or for another address.
        /// </exception>
        /// <exception cref="NotSupportedException">
        /// A bzip2 track uses the "randomised" mode of bzip2 before 0.9.5.
        /// </exception>
        public int ReadTrack(int cylinder, int head, Span<byte> buffer)
        {
            ThrowIfDisposed();
            _device.CheckAddress(cylinder, head, _cylinders);
            if (buffer.Length < _trackSize)
            {
                throw new ArgumentException("Buffer must be at least TrackSize (" + _trackSize + ") bytes.", nameof(buffer));
            }
            int track = cylinder * _heads + head;
            if (_format == CkdImageFormat.Plain)
            {
                ReadExactly((long)HeaderSize + (long)track * _trackSize, buffer.Slice(0, _trackSize));
                return CkdTrack.Validate(buffer.Slice(0, _trackSize), cylinder, head);
            }
            return ReadCompressedTrack(track, cylinder, head, buffer);
        }

        /// <summary>
        /// Reads one track into a new array of its used length.
        /// </summary>
        /// <param name="cylinder">
        /// Cylinder.
        /// </param>
        /// <param name="head">
        /// Head.
        /// </param>
        /// <returns>
        /// The track image.
        /// </returns>
        public byte[] ReadTrack(int cylinder, int head)
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(_trackSize);
            try
            {
                int length = ReadTrack(cylinder, head, rented);
                return rented.AsSpan(0, length).ToArray();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        /// <summary>
        /// Replaces one track.
        /// </summary>
        /// <param name="cylinder">
        /// Cylinder.
        /// </param>
        /// <param name="head">
        /// Head.
        /// </param>
        /// <param name="track">
        /// A well-formed track image for this address (see <see cref="CkdTrack.Validate"/>); bytes after the end-of-track marker are ignored.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// The image is read-only.
        /// </exception>
        public void WriteTrack(int cylinder, int head, ReadOnlySpan<byte> track)
        {
            ThrowIfDisposed();
            if (!_writable)
            {
                throw new InvalidOperationException("The CKD image was opened read-only.");
            }
            _device.CheckAddress(cylinder, head, _cylinders);
            int length = CkdTrack.Validate(track, cylinder, head);
            if (length > _trackSize)
            {
                throw new ArgumentException("Track image is " + length + " bytes; the track slot is " + _trackSize + ".", nameof(track));
            }
            int index = cylinder * _heads + head;
            if (_format == CkdImageFormat.Plain)
            {
                byte[] slot = ArrayPool<byte>.Shared.Rent(_trackSize);
                try
                {
                    Span<byte> s = slot.AsSpan(0, _trackSize);
                    s.Clear();
                    track.Slice(0, length).CopyTo(s);
                    _file.Position = (long)HeaderSize + (long)index * _trackSize;
                    _file.Write(s);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(slot);
                }
                return;
            }
            WriteCompressedTrack(index, track.Slice(0, length));
        }

        /// <summary>
        /// Reads the record whose count is exactly CCHHR = (cylinder, head, record) from that track.
        /// </summary>
        /// <param name="cylinder">
        /// Cylinder (also the track read).
        /// </param>
        /// <param name="head">
        /// Head (also the track read).
        /// </param>
        /// <param name="record">
        /// R.
        /// </param>
        /// <param name="count">
        /// The record's count when found.
        /// </param>
        /// <param name="key">
        /// The key bytes when found.
        /// </param>
        /// <param name="data">
        /// The data bytes when found.
        /// </param>
        /// <returns>
        /// False when the track has no such record.
        /// </returns>
        public bool TryReadRecord(int cylinder, int head, byte record, out CkdRecordCount count, out byte[] key, out byte[] data)
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(_trackSize);
            try
            {
                int length = ReadTrack(cylinder, head, rented);
                ReadOnlySpan<byte> t = rented.AsSpan(0, length);
                if (CkdTrack.TryFindRecord(t, (ushort)cylinder, (ushort)head, record, out CkdRecord found))
                {
                    count = found.Count;
                    key = found.Key(t).ToArray();
                    data = found.Data(t).ToArray();
                    return true;
                }
                count = default;
                key = Array.Empty<byte>();
                data = Array.Empty<byte>();
                return false;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        /// <summary>
        /// Writes the compressed image's free-space list and header. Called by <see cref="Dispose"/>.
        /// </summary>
        public void Flush()
        {
            ThrowIfDisposed();
            if (_format == CkdImageFormat.Compressed && _dirty)
            {
                WriteFreeSpaceAndHeader();
                _dirty = false;
            }
            _file.Flush();
        }

        /// <summary>
        /// Open the image file. When Windows says another program has the file open (a sharing or
        /// lock violation), the open is tried again for up to <see cref="InUseWaitMilliseconds"/>
        /// before the error is passed on unchanged. A file just written - a new image from
        /// <see cref="Create"/>, a copy, a download - is often opened for a moment by the virus
        /// scanner or the search indexer right after it is closed; a writable open asks for no
        /// sharing, so it failed during that moment (seen in the S/370 tests on 2026-12-10, which
        /// create a disk image and open it a millisecond later).
        /// </summary>
        /// <param name="path">
        /// Image file.
        /// </param>
        /// <param name="writable">
        /// True for read/write without sharing, false for read with read sharing.
        /// </param>
        /// <returns>
        /// The open file.
        /// </returns>
        private static FileStream OpenFile(string path, bool writable)
        {
            long deadline = Environment.TickCount64 + InUseWaitMilliseconds;
            while (true)
            {
                try
                {
                    return writable
                        ? new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)
                        : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                }
                catch (IOException e) when (IsInUse(e) && Environment.TickCount64 < deadline)
                {
                    Thread.Sleep(InUseRetryMilliseconds);
                }
            }
        }

        /// <summary>
        /// True when the error is Windows' ERROR_SHARING_VIOLATION (32) or ERROR_LOCK_VIOLATION (33): another program has the file open.
        /// </summary>
        /// <param name="e">
        /// The error.
        /// </param>
        /// <returns>
        /// True for a file in use.
        /// </returns>
        private static bool IsInUse(IOException e)
        {
            int code = e.HResult & 0xFFFF;
            return code == 32 || code == 33;
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            try
            {
                if (_writable)
                {
                    Flush();
                }
            }
            finally
            {
                _disposed = true;
                _file.Dispose();
            }
        }

        /// <summary>
        /// Builds a null track: home address and R0 (8 zero bytes), then for format 0 an end-of-file
        /// record R1 (KL 0, DL 0), for format 2 twelve 4096-byte zero records, then the end-of-track
        /// marker (format description, "null track formats").
        /// </summary>
        /// <param name="buffer">
        /// Destination.
        /// </param>
        /// <param name="cylinder">
        /// Cylinder.
        /// </param>
        /// <param name="head">
        /// Head.
        /// </param>
        /// <param name="nullFormat">
        /// 0, 1 or 2.
        /// </param>
        /// <returns>
        /// Used length.
        /// </returns>
        internal static int BuildNullTrack(Span<byte> buffer, int cylinder, int head, int nullFormat)
        {
            ushort cc = (ushort)cylinder;
            ushort hh = (ushort)head;
            buffer[0] = 0;
            BinaryPrimitives.WriteUInt16BigEndian(buffer.Slice(1), cc);
            BinaryPrimitives.WriteUInt16BigEndian(buffer.Slice(3), hh);
            int pos = CkdDeviceGeometry.TrackHeaderSize;
            new CkdRecordCount(cc, hh, 0, 0, CkdDeviceGeometry.Record0DataLength).Write(buffer.Slice(pos));
            pos += CkdDeviceGeometry.CountSize;
            buffer.Slice(pos, CkdDeviceGeometry.Record0DataLength).Clear();
            pos += CkdDeviceGeometry.Record0DataLength;
            if (nullFormat == 0)
            {
                new CkdRecordCount(cc, hh, 1, 0, 0).Write(buffer.Slice(pos));
                pos += CkdDeviceGeometry.CountSize;
            }
            else if (nullFormat == 2)
            {
                int needed = pos + 12 * (CkdDeviceGeometry.CountSize + NullTrackFormat2RecordLength) + CkdTrack.EndOfTrackSize;
                if (needed > buffer.Length)
                {
                    throw new NotSupportedException("Null track format 2 (twelve 4096-byte records) does not fit this device's track slot.");
                }
                for (int r = 1; r <= 12; r++)
                {
                    new CkdRecordCount(cc, hh, (byte)r, 0, NullTrackFormat2RecordLength).Write(buffer.Slice(pos));
                    pos += CkdDeviceGeometry.CountSize;
                    buffer.Slice(pos, NullTrackFormat2RecordLength).Clear();
                    pos += NullTrackFormat2RecordLength;
                }
            }
            else if (nullFormat != 1)
            {
                throw new InvalidDataException("Null track format " + nullFormat + " is not 0, 1 or 2.");
            }
            buffer.Slice(pos, CkdTrack.EndOfTrackSize).Fill(0xFF);
            return pos + CkdTrack.EndOfTrackSize;
        }

        private static CkdImage OpenStream(string path, FileStream file, bool writable)
        {
            byte[] header = new byte[HeaderSize];
            if (file.Length < HeaderSize)
            {
                throw new InvalidDataException("File is shorter than a CKD device header: " + path);
            }
            file.Position = 0;
            file.ReadExactly(header);
            string id = Encoding.ASCII.GetString(header, 0, 8);
            CkdImageFormat format;
            switch (id)
            {
                case "CKD_P370":
                    format = CkdImageFormat.Plain;
                    break;
                case "CKD_C370":
                    format = CkdImageFormat.Compressed;
                    break;
                case "CKD_S370":
                case "CKD_S064":
                    throw new NotSupportedException("'" + id + "' is a shadow file (changes on top of a base image); shadow files are not supported.");
                case "CKD_P064":
                case "CKD_C064":
                    throw new NotSupportedException("'" + id + "' is a 64-bit CKD image; only the 32-bit 'CKD_P370' and 'CKD_C370' images are supported.");
                default:
                    if (id.StartsWith("FBA_", StringComparison.Ordinal))
                    {
                        throw new NotSupportedException("'" + id + "' is an FBA (fixed block) image, not a CKD image.");
                    }
                    throw new InvalidDataException("Not a CKD image (header id is not CKD_P370/CKD_C370): " + path);
            }

            int heads = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
            int trackSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
            byte typeLow = header[16];
            byte fileSequence = header[17];
            if (fileSequence != 0)
            {
                throw new NotSupportedException("CKD image is one file of a set split over several files (sequence " + fileSequence + "); split images are not supported.");
            }
            CkdDeviceGeometry device = CkdDeviceTable.FindByTypeLowByte(typeLow);
            if (heads != device.Heads || trackSize != device.ImageTrackSize)
            {
                throw new NotSupportedException("CKD image header gives " + heads + " heads and a " + trackSize + "-byte track slot for a "
                    + device.DeviceType.ToString("X4", System.Globalization.CultureInfo.InvariantCulture) + "; the device table has "
                    + device.Heads + " heads and " + device.ImageTrackSize + ". This variant is not supported.");
            }
            string serial = Encoding.ASCII.GetString(header, 20, 12).TrimEnd('\0', ' ');

            if (format == CkdImageFormat.Plain)
            {
                long body = file.Length - HeaderSize;
                long cylinderBytes = (long)heads * trackSize;
                if (body <= 0 || body % cylinderBytes != 0)
                {
                    throw new InvalidDataException("Plain CKD image length " + file.Length + " is not the header plus whole cylinders of " + cylinderBytes + " bytes.");
                }
                return new CkdImage(path, file, writable, device, format, heads, trackSize, (int)(body / cylinderBytes), serial, null, null, null);
            }

            byte[] ch = new byte[HeaderSize];
            if (file.Length < L1Offset)
            {
                throw new InvalidDataException("Compressed CKD image is shorter than its two headers: " + path);
            }
            file.Position = HeaderSize;
            file.ReadExactly(ch);
            if ((ch[ChOptions] & OptionBigEndian) != 0)
            {
                throw new NotSupportedException("Compressed CKD image is in big-endian order (option bit 0x02); only little-endian images are supported.");
            }
            int numL1 = BinaryPrimitives.ReadInt32LittleEndian(ch.AsSpan(ChNumL1));
            int numL2 = BinaryPrimitives.ReadInt32LittleEndian(ch.AsSpan(ChNumL2));
            int cylinders = (int)BinaryPrimitives.ReadUInt32LittleEndian(ch.AsSpan(ChCylinders));
            if (numL2 != L2Entries)
            {
                throw new InvalidDataException("Compressed CKD image has " + numL2 + " entries per L2 table; the format has 256.");
            }
            if (cylinders <= 0 || numL1 < ((long)cylinders * heads + L2Entries - 1) / L2Entries)
            {
                throw new InvalidDataException("Compressed CKD image has " + cylinders + " cylinders but only " + numL1 + " L1 entries.");
            }
            if (ch[ChNullFormat] > 2)
            {
                throw new InvalidDataException("Compressed CKD image null track format is " + ch[ChNullFormat] + "; the format has 0, 1 and 2.");
            }
            uint[] l1 = new uint[numL1];
            byte[] l1Bytes = new byte[numL1 * 4];
            file.Position = L1Offset;
            file.ReadExactly(l1Bytes);
            for (int i = 0; i < numL1; i++)
            {
                l1[i] = BinaryPrimitives.ReadUInt32LittleEndian(l1Bytes.AsSpan(i * 4));
            }
            List<FreeBlock>? free = null;
            if (writable)
            {
                free = FindFreeSpace(file, ch, l1, cylinders * heads, path);
            }
            return new CkdImage(path, file, writable, device, format, heads, trackSize, cylinders, serial, ch, l1, free);
        }

        /// <summary>
        /// Works out the free space from the L1 and L2 tables, and puts the file size, the bytes in
        /// use and the space inside used areas right in the header.
        /// </summary>
        /// <remarks>
        /// The free-space list in the file is not used: the list and the header are only written when
        /// the image is closed, so after a program that was killed they are older than the tables.
        /// The old form of the list is a chain INSIDE the free areas, which later track writes fill, and
        /// the old file size may lie before tracks written since. Trusting them hands out space that
        /// holds tracks, or cuts tracks off the end. The tables are written with every track, so they
        /// say what is in use. (The two list forms, format description and the image tools' free-space
        /// reader: the chain just described, and a table "FREE_BLK" of (offset, length) pairs at the
        /// first free offset. A table at the end of the file is not part of the counted file size; it
        /// is cut off when the image is next written.)
        /// </remarks>
        /// <param name="file">
        /// The image file.
        /// </param>
        /// <param name="ch">
        /// The compressed header; changed in memory only.
        /// </param>
        /// <param name="l1">
        /// The L1 table.
        /// </param>
        /// <param name="tracks">
        /// Number of tracks of the volume.
        /// </param>
        /// <param name="path">
        /// Image path, for messages.
        /// </param>
        /// <returns>
        /// The free areas, in file order.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Two areas overlap, or an area lies outside the file.
        /// </exception>
        private static List<FreeBlock> FindFreeSpace(FileStream file, byte[] ch, uint[] l1, int tracks, string path)
        {
            uint start = (uint)(L1Offset + l1.Length * 4);
            List<FreeBlock> used = new List<FreeBlock>();
            long bytesInUse = start;
            long imbedded = 0;
            byte[] table = new byte[L2TableSize];
            for (int i = 0; i < l1.Length; i++)
            {
                uint at = l1[i];
                if (at == 0 || at == NoTable)
                {
                    continue;
                }
                if ((ulong)at + L2TableSize > (ulong)file.Length)
                {
                    throw new InvalidDataException("Compressed CKD image " + path + ": L2 table " + i + " lies past the end of the file.");
                }
                used.Add(new FreeBlock(at, L2TableSize));
                bytesInUse += L2TableSize;
                file.Position = at;
                file.ReadExactly(table);
                for (int t = 0; t < L2Entries; t++)
                {
                    ReadOnlySpan<byte> entry = table.AsSpan(t * L2EntrySize, L2EntrySize);
                    uint offset = BinaryPrimitives.ReadUInt32LittleEndian(entry);
                    if (offset == 0 || offset == NoTable)
                    {
                        continue;
                    }
                    int length = BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(4));
                    int size = Math.Max(length, BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(6)));
                    if ((long)i * L2Entries + t >= tracks || (ulong)offset + (uint)length > (ulong)file.Length)
                    {
                        throw new InvalidDataException("Compressed CKD image " + path + ": track " + ((long)i * L2Entries + t) + " lies outside the volume or past the end of the file.");
                    }
                    used.Add(new FreeBlock(offset, (uint)size));
                    bytesInUse += length;
                    imbedded += size - length;
                }
            }
            used.Sort(static (a, b) => a.Offset.CompareTo(b.Offset));
            List<FreeBlock> free = new List<FreeBlock>();
            ulong end = start;
            for (int i = 0; i < used.Count; i++)
            {
                FreeBlock area = used[i];
                if (area.Offset < end)
                {
                    throw new InvalidDataException("Compressed CKD image " + path + ": two areas overlap at offset " + area.Offset + "; the image is damaged.");
                }
                if (area.Offset > end)
                {
                    free.Add(new FreeBlock((uint)end, area.Offset - (uint)end));
                }
                end = (ulong)area.Offset + area.Length;
            }
            if (end > uint.MaxValue)
            {
                throw new InvalidDataException("Compressed CKD image " + path + " is larger than 4 GB, the limit of the 32-bit format.");
            }
            BinaryPrimitives.WriteUInt32LittleEndian(ch.AsSpan(ChSize), (uint)end);
            BinaryPrimitives.WriteUInt32LittleEndian(ch.AsSpan(ChUsed), (uint)bytesInUse);
            BinaryPrimitives.WriteUInt32LittleEndian(ch.AsSpan(ChFreeImbedded), (uint)imbedded);
            return free;
        }

        private int ReadCompressedTrack(int track, int cylinder, int head, Span<byte> buffer)
        {
            uint table = _l1![track >> 8];
            int nullFormat;
            if (table == 0 || table == NoTable)
            {
                // No L2 table: every track in this group of 256 is a null track of the header's format.
                nullFormat = ResolveNullFormat(table == 0 ? _compressedHeader![ChNullFormat] : 0);
                return CheckedNullTrack(buffer, cylinder, head, nullFormat);
            }
            Span<byte> entry = stackalloc byte[L2EntrySize];
            ReadExactly(table + (long)(track & 0xFF) * L2EntrySize, entry);
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            ushort length = BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(4));
            if (offset == 0 || offset == NoTable)
            {
                nullFormat = ResolveNullFormat(offset == 0 ? length : 0);
                return CheckedNullTrack(buffer, cylinder, head, nullFormat);
            }
            if (length < CkdDeviceGeometry.TrackHeaderSize || length > _trackSize)
            {
                throw new InvalidDataException("Track " + track + " has a stored length of " + length + " bytes.");
            }
            byte[] stored = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                ReadExactly(offset, stored.AsSpan(0, length));
                byte first = stored[0];
                if ((first & ~3) != 0)
                {
                    throw new InvalidDataException("Track " + track + " header byte 0 is 0x" + first.ToString("X2", System.Globalization.CultureInfo.InvariantCulture) + "; only the low 2 bits (compression) may be set.");
                }
                CkdCompression compression = (CkdCompression)(first & 3);
                int used;
                switch (compression)
                {
                    case CkdCompression.None:
                        stored.AsSpan(0, length).CopyTo(buffer);
                        used = length;
                        break;
                    case CkdCompression.Zlib:
                        stored.AsSpan(0, CkdDeviceGeometry.TrackHeaderSize).CopyTo(buffer);
                        buffer[0] = 0;
                        used = CkdDeviceGeometry.TrackHeaderSize + Inflate(stored, length, buffer.Slice(CkdDeviceGeometry.TrackHeaderSize, _trackSize - CkdDeviceGeometry.TrackHeaderSize), track);
                        break;
                    case CkdCompression.Bzip2:
                        stored.AsSpan(0, CkdDeviceGeometry.TrackHeaderSize).CopyTo(buffer);
                        buffer[0] = 0;
                        used = CkdDeviceGeometry.TrackHeaderSize + Bunzip(stored, length, buffer.Slice(CkdDeviceGeometry.TrackHeaderSize, _trackSize - CkdDeviceGeometry.TrackHeaderSize), track);
                        break;
                    default:
                        throw new InvalidDataException("Track " + track + " names compression 3, which the format does not define.");
                }
                int valid = CkdTrack.Validate(buffer.Slice(0, used), cylinder, head);
                if (valid != used)
                {
                    throw new InvalidDataException("Track " + track + " has " + (used - valid) + " bytes after its end-of-track marker.");
                }
                return valid;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(stored);
            }
        }

        private static int Inflate(byte[] stored, int length, Span<byte> destination, int track)
        {
            using MemoryStream input = new MemoryStream(stored, CkdDeviceGeometry.TrackHeaderSize, length - CkdDeviceGeometry.TrackHeaderSize, writable: false);
            using ZLibStream z = new ZLibStream(input, CompressionMode.Decompress);
            int total = 0;
            while (true)
            {
                if (total == destination.Length)
                {
                    // The slot is full: anything more is a damaged track.
                    Span<byte> probe = stackalloc byte[1];
                    if (z.Read(probe) != 0)
                    {
                        throw new InvalidDataException("Track " + track + " expands to more than the track slot.");
                    }
                    return total;
                }
                int n = z.Read(destination.Slice(total));
                if (n == 0)
                {
                    return total;
                }
                total += n;
            }
        }

        /// <summary>
        /// Decodes a bzip2 track body. The image tools store one complete bzip2 stream after the
        /// 5-byte track header (format description, compression 2). Any damage, a CRC mismatch
        /// included, is reported as a damaged track.
        /// </summary>
        private static int Bunzip(byte[] stored, int length, Span<byte> destination, int track)
        {
            try
            {
                return Bzip2Decoder.Decompress(stored.AsSpan(CkdDeviceGeometry.TrackHeaderSize, length - CkdDeviceGeometry.TrackHeaderSize), destination);
            }
            catch (InvalidDataException e)
            {
                throw new InvalidDataException("Track " + track + " (bzip2) is damaged: " + e.Message, e);
            }
        }

        private int ResolveNullFormat(int fromEntry)
        {
            // Format description / image tools: a length 0..2 in the entry names the null format,
            // anything else uses the header's; and an entry of 0 on an image whose header says
            // format 2 means format 2 (a compatibility rule kept by the image tools).
            int headerFormat = _compressedHeader![ChNullFormat];
            if (fromEntry < 0 || fromEntry > 2)
            {
                return headerFormat;
            }
            if (fromEntry == 0 && headerFormat == 2)
            {
                return 2;
            }
            return fromEntry;
        }

        private int CheckedNullTrack(Span<byte> buffer, int cylinder, int head, int nullFormat)
        {
            return BuildNullTrack(buffer.Slice(0, _trackSize), cylinder, head, nullFormat);
        }

        private void WriteCompressedTrack(int track, ReadOnlySpan<byte> image)
        {
            byte[] stored = ArrayPool<byte>.Shared.Rent(_trackSize + 64);
            try
            {
                int storedLength = Compress(image, stored);
                uint table = _l1![track >> 8];
                if (table == 0 || table == NoTable)
                {
                    table = CreateL2Table(track >> 8, table == 0 ? _compressedHeader![ChNullFormat] : 0);
                }
                long entryOffset = table + (long)(track & 0xFF) * L2EntrySize;
                Span<byte> entry = stackalloc byte[L2EntrySize];
                ReadExactly(entryOffset, entry);
                uint oldOffset = BinaryPrimitives.ReadUInt32LittleEndian(entry);
                ushort oldLength = BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(4));
                ushort oldSize = BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(6));
                uint newOffset;
                ushort newSize;
                bool hadSpace = oldOffset != 0 && oldOffset != NoTable;
                if (hadSpace && storedLength <= oldSize)
                {
                    // Rewrite in place; the rest of the old area becomes space inside a used area.
                    newOffset = oldOffset;
                    newSize = oldSize;
                    AddUsed(storedLength - oldLength);
                    AddImbedded(oldLength - storedLength);
                }
                else
                {
                    if (hadSpace)
                    {
                        AddUsed(-oldLength);
                        AddImbedded(-(oldSize - oldLength));
                        Release(oldOffset, oldSize);
                    }
                    newOffset = Allocate((uint)storedLength);
                    newSize = (ushort)storedLength;
                    AddUsed(storedLength);
                }
                _file.Position = newOffset;
                _file.Write(stored, 0, storedLength);
                BinaryPrimitives.WriteUInt32LittleEndian(entry, newOffset);
                BinaryPrimitives.WriteUInt16LittleEndian(entry.Slice(4), (ushort)storedLength);
                BinaryPrimitives.WriteUInt16LittleEndian(entry.Slice(6), newSize);
                _file.Position = entryOffset;
                _file.Write(entry);
                // To the operating system at once: a killed program then loses no written track (the
                // next open works out the free space from the tables).
                _file.Flush();
                _dirty = true;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(stored);
            }
        }

        private int Compress(ReadOnlySpan<byte> image, byte[] stored)
        {
            image.Slice(0, CkdDeviceGeometry.TrackHeaderSize).CopyTo(stored);
            if (_writeCompression == CkdCompression.Zlib && image.Length >= CompressMinimum)
            {
                using MemoryStream output = new MemoryStream();
                using (ZLibStream z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
                {
                    z.Write(image.Slice(CkdDeviceGeometry.TrackHeaderSize));
                }
                int packed = (int)output.Length;
                if (CkdDeviceGeometry.TrackHeaderSize + packed < image.Length)
                {
                    stored[0] = (byte)CkdCompression.Zlib;
                    output.GetBuffer().AsSpan(0, packed).CopyTo(stored.AsSpan(CkdDeviceGeometry.TrackHeaderSize));
                    return CkdDeviceGeometry.TrackHeaderSize + packed;
                }
            }
            // Stored as it is (short track, compression off, or compression did not save space).
            stored[0] = (byte)CkdCompression.None;
            image.Slice(CkdDeviceGeometry.TrackHeaderSize).CopyTo(stored.AsSpan(CkdDeviceGeometry.TrackHeaderSize));
            return image.Length;
        }

        private uint CreateL2Table(int l1Index, int nullFormat)
        {
            // Every entry starts as "null track of the format that applied before" so tracks not yet
            // written read back exactly as they did without a table.
            byte[] table = new byte[L2TableSize];
            for (int i = 0; i < L2Entries; i++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(i * L2EntrySize + 4), (ushort)nullFormat);
                BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(i * L2EntrySize + 6), (ushort)nullFormat);
            }
            uint offset = Allocate(L2TableSize);
            AddUsed(L2TableSize);
            _file.Position = offset;
            _file.Write(table);
            _l1![l1Index] = offset;
            Span<byte> l1Entry = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(l1Entry, offset);
            _file.Position = L1Offset + (long)l1Index * 4;
            _file.Write(l1Entry);
            _dirty = true;
            return offset;
        }

        private uint Allocate(uint length)
        {
            List<FreeBlock> free = _free!;
            for (int i = 0; i < free.Count; i++)
            {
                FreeBlock b = free[i];
                if (b.Length == length)
                {
                    free.RemoveAt(i);
                    return b.Offset;
                }
                if (b.Length >= length + FreeMinimum)
                {
                    free[i] = new FreeBlock(b.Offset + length, b.Length - length);
                    return b.Offset;
                }
            }
            uint size = GetHeader(ChSize);
            ulong end = (ulong)size + length;
            if (end > uint.MaxValue)
            {
                throw new IOException("Compressed CKD image would grow past 4 GB, the limit of the 32-bit format.");
            }
            SetHeader(ChSize, (uint)end);
            return size;
        }

        private void Release(uint offset, uint length)
        {
            List<FreeBlock> free = _free!;
            int i = 0;
            while (i < free.Count && free[i].Offset < offset)
            {
                i++;
            }
            free.Insert(i, new FreeBlock(offset, length));
            // Join with the following and the preceding free area when they touch.
            if (i + 1 < free.Count && free[i].Offset + free[i].Length == free[i + 1].Offset)
            {
                free[i] = new FreeBlock(free[i].Offset, free[i].Length + free[i + 1].Length);
                free.RemoveAt(i + 1);
            }
            if (i > 0 && free[i - 1].Offset + free[i - 1].Length == free[i].Offset)
            {
                free[i - 1] = new FreeBlock(free[i - 1].Offset, free[i - 1].Length + free[i].Length);
                free.RemoveAt(i);
                i--;
            }
            // A free area at the very end of the file shrinks the file instead.
            if (free[i].Offset + free[i].Length == GetHeader(ChSize))
            {
                SetHeader(ChSize, free[i].Offset);
                free.RemoveAt(i);
            }
        }

        private void WriteFreeSpaceAndHeader()
        {
            // Old-form chain (see FindFreeSpace): it needs no extra space, and the image tools read it.
            List<FreeBlock> free = _free!;
            uint total = 0;
            uint largest = 0;
            Span<byte> pair = stackalloc byte[8];
            for (int i = 0; i < free.Count; i++)
            {
                FreeBlock b = free[i];
                uint next = i + 1 < free.Count ? free[i + 1].Offset : 0;
                BinaryPrimitives.WriteUInt32LittleEndian(pair, next);
                BinaryPrimitives.WriteUInt32LittleEndian(pair.Slice(4), b.Length);
                _file.Position = b.Offset;
                _file.Write(pair);
                total += b.Length;
                if (b.Length > largest)
                {
                    largest = b.Length;
                }
            }
            SetHeader(ChFreeOffset, free.Count > 0 ? free[0].Offset : 0);
            SetHeader(ChFreeNumber, (uint)free.Count);
            SetHeader(ChFreeTotal, total + GetHeader(ChFreeImbedded));
            SetHeader(ChFreeLargest, largest);
            _compressedHeader![ChOptions] |= OptionOpenedReadWrite;
            _file.Position = HeaderSize;
            _file.Write(_compressedHeader);
            uint size = GetHeader(ChSize);
            if (_file.Length != size)
            {
                _file.SetLength(size);
            }
        }

        private void AddUsed(int delta)
        {
            SetHeader(ChUsed, (uint)((long)GetHeader(ChUsed) + delta));
        }

        private void AddImbedded(int delta)
        {
            SetHeader(ChFreeImbedded, (uint)((long)GetHeader(ChFreeImbedded) + delta));
        }

        private uint GetHeader(int offset)
        {
            return BinaryPrimitives.ReadUInt32LittleEndian(_compressedHeader.AsSpan(offset));
        }

        private void SetHeader(int offset, uint value)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(_compressedHeader.AsSpan(offset), value);
        }

        private void ReadExactly(long offset, Span<byte> destination)
        {
            if (offset + destination.Length > _file.Length)
            {
                throw new InvalidDataException("CKD image read at offset " + offset + " for " + destination.Length + " bytes runs past the end of the file (" + _file.Length + " bytes).");
            }
            _file.Position = offset;
            _file.ReadExactly(destination);
        }

        private void ThrowIfDisposed()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        /// <summary>
        /// One free area in a compressed image.
        /// </summary>
        private readonly struct FreeBlock
        {
            public FreeBlock(uint offset, uint length)
            {
                Offset = offset;
                Length = length;
            }

            public uint Offset { get; }

            public uint Length { get; }
        }
    }
}
