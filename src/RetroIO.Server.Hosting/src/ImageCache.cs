//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace RetroIO.Server.Hosting;

/// <summary>
/// Unpacks gzip-packed disk images (<c>.img.gz</c>) once into a cache folder and hands back the
/// unpacked file, so the same packed image is never unpacked twice.
/// </summary>
/// <remarks>
/// <para>
/// The unpacked file is named by the MD5 of the PACKED file (<c>&lt;md5&gt;.img</c>), so two copies of
/// the same packed image share one unpacked file, and a changed packed file gets a new one.
/// </para>
/// <para>
/// The image is unpacked into a temporary name first and renamed when it is complete, so a run that
/// stops half-way never leaves a broken image that a later run would take as finished. A packed file
/// that is not valid gzip fails with <see cref="InvalidDataException"/> and leaves nothing behind.
/// </para>
/// <para>
/// The cached image is served read-only: it is a copy, and a change to it would be lost the next time
/// the packed file changes.
/// </para>
/// </remarks>
public sealed class ImageCache
{
    private static readonly object Gate = new object();
    private readonly string _folder;

    /// <summary>
    /// Initialises a cache over a folder; the folder is made when first needed.
    /// </summary>
    /// <param name="folder">
    /// The cache folder, normally inside the server's data folder.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown when the folder is empty.
    /// </exception>
    public ImageCache(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            throw new ArgumentException("A cache folder is required.", nameof(folder));
        }

        _folder = Path.GetFullPath(folder);
    }

    /// <summary>
    /// Gets the cache folder.
    /// </summary>
    public string Folder => _folder;

    /// <summary>
    /// Gets the number of images unpacked by this cache object since it was made (a cache hit does not
    /// count). For logs and tests.
    /// </summary>
    public int UnpackCount { get; private set; }

    /// <summary>
    /// Tells whether a path names a gzip-packed image, by its <c>.gz</c> ending.
    /// </summary>
    /// <param name="path">
    /// The image path.
    /// </param>
    /// <returns>
    /// True for a name ending in <c>.gz</c>, in any case.
    /// </returns>
    public static bool IsPacked(string path)
    {
        return path != null && path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Gets the unpacked copy of a packed image, unpacking it the first time.
    /// </summary>
    /// <param name="packedPath">
    /// The <c>.img.gz</c> file.
    /// </param>
    /// <returns>
    /// The full path of the unpacked image in the cache.
    /// </returns>
    /// <exception cref="FileNotFoundException">
    /// Thrown when the packed file is not there.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when the packed file is not valid gzip; nothing is left in the cache.
    /// </exception>
    public string Unpack(string packedPath)
    {
        if (!File.Exists(packedPath))
        {
            throw new FileNotFoundException("The packed image " + packedPath + " is not there.", packedPath);
        }

        string md5 = Md5Of(packedPath);
        return Unpack(packedPath, md5);
    }

    /// <summary>
    /// Gets the unpacked copy of a packed image whose MD5 is already known, unpacking it the first time.
    /// </summary>
    /// <param name="packedPath">
    /// The <c>.img.gz</c> file.
    /// </param>
    /// <param name="key">
    /// The name to keep the unpacked image under (an MD5 in lower-case hexadecimal).
    /// </param>
    /// <returns>
    /// The full path of the unpacked image in the cache.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// Thrown when the packed file is not valid gzip; nothing is left in the cache.
    /// </exception>
    public string Unpack(string packedPath, string key)
    {
        string target = PathFor(key);
        lock (Gate)
        {
            if (File.Exists(target))
            {
                return target;
            }

            Directory.CreateDirectory(_folder);
            string partial = target + ".part-" + Guid.NewGuid().ToString("N");
            try
            {
                uint crc = 0xFFFFFFFFu;
                long length = 0;
                using (FileStream input = new FileStream(packedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (GZipStream gzip = new GZipStream(input, CompressionMode.Decompress))
                using (FileStream output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] buffer = new byte[81920];
                    int read;
                    while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        crc = Crc32Update(crc, buffer, read);
                        length += read;
                        output.Write(buffer, 0, read);
                    }
                }

                CheckTrailer(packedPath, crc ^ 0xFFFFFFFFu, length);

                File.Move(partial, target);
                UnpackCount++;
                return target;
            }
            catch
            {
                if (File.Exists(partial))
                {
                    File.Delete(partial);
                }

                throw;
            }
        }
    }

    /// <summary>
    /// Checks the unpacked bytes against the gzip trailer: the last eight bytes of the file are the
    /// CRC-32 of the unpacked data and its length modulo 2^32, both low byte first (RFC 1952, 2.3.1).
    /// </summary>
    /// <param name="packedPath">
    /// The packed file.
    /// </param>
    /// <param name="crc">
    /// The CRC-32 of what was unpacked.
    /// </param>
    /// <param name="length">
    /// How many bytes were unpacked.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// Thrown when the file is too short to hold a trailer or the trailer does not match.
    /// </exception>
    /// <remarks>
    /// The .NET gzip reader stops quietly at the end of a cut-off file, so a half-downloaded image
    /// would otherwise unpack into a short image without any error. Only one gzip member is checked:
    /// the trailer read is the one at the end of the file.
    /// </remarks>
    private static void CheckTrailer(string packedPath, uint crc, long length)
    {
        Span<byte> trailer = stackalloc byte[8];
        using (FileStream input = new FileStream(packedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (input.Length < 18)
            {
                throw new InvalidDataException("The packed image " + packedPath + " is too short to be a gzip file.");
            }

            input.Seek(-8, SeekOrigin.End);
            input.ReadExactly(trailer);
        }

        uint wantedCrc = (uint)(trailer[0] | (trailer[1] << 8) | (trailer[2] << 16) | (trailer[3] << 24));
        uint wantedLength = (uint)(trailer[4] | (trailer[5] << 8) | (trailer[6] << 16) | (trailer[7] << 24));
        if (wantedCrc != crc || wantedLength != (uint)length)
        {
            throw new InvalidDataException(
                "The packed image " + packedPath + " is damaged or cut short: what it unpacks to does not match its own check values.");
        }
    }

    private static readonly uint[] CrcTable = MakeCrcTable();

    private static uint[] MakeCrcTable()
    {
        // CRC-32 as gzip uses it (RFC 1952, 8): polynomial 0xEDB88320, bits taken low first.
        uint[] table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }

    private static uint Crc32Update(uint crc, byte[] data, int count)
    {
        for (int i = 0; i < count; i++)
        {
            crc = CrcTable[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    /// <summary>
    /// Gets where the unpacked image for a key is kept, whether or not it is there yet.
    /// </summary>
    /// <param name="key">
    /// The MD5 in hexadecimal.
    /// </param>
    /// <returns>
    /// The full path.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the key is not hexadecimal, so it can never reach outside the cache folder.
    /// </exception>
    public string PathFor(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            throw new ArgumentException("A cache key is required.", nameof(key));
        }

        for (int i = 0; i < key.Length; i++)
        {
            if (!Uri.IsHexDigit(key[i]))
            {
                throw new ArgumentException("A cache key is an MD5 in hexadecimal; '" + key + "' is not.", nameof(key));
            }
        }

        return Path.Combine(_folder, key.ToLowerInvariant() + ".img");
    }

    /// <summary>
    /// Works out the MD5 of a file, in lower-case hexadecimal.
    /// </summary>
    /// <param name="path">
    /// The file.
    /// </param>
    /// <returns>
    /// The MD5.
    /// </returns>
    public static string Md5Of(string path)
    {
        using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            byte[] hash = MD5.HashData(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
    }
}
