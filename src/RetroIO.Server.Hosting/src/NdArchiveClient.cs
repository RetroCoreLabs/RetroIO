//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RetroIO.Server.Hosting;

/// <summary>
/// One disk image in the Norsk Data software archive's catalogue.
/// </summary>
public sealed class NdArchiveImage
{
    /// <summary>
    /// Gets or sets the MD5 of the UNPACKED image, in lower-case hexadecimal. It is the image's key
    /// and the name of its folder under <c>images/</c>.
    /// </summary>
    public string Md5 { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the catalogue's own id for the image, for example <c>img-008d5872655b</c>.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the pack name written on the image (the catalogue's volume name), for example
    /// <c>ND-COBOL</c>; empty when the catalogue has none.
    /// </summary>
    public string PackName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the image's file name in the archive, without <c>.img.gz</c>.
    /// </summary>
    public string ImageName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the product the image belongs to, or empty when the catalogue names none.
    /// </summary>
    public string Product { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the size of the unpacked image in bytes.
    /// </summary>
    public long SizeBytes { get; set; }

    /// <summary>
    /// Gets or sets the kind of medium, for example <c>floppy</c>.
    /// </summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the path of the packed image inside the archive, for example
    /// <c>images/&lt;md5&gt;/&lt;name&gt;.img.gz</c>.
    /// </summary>
    public string ImagePath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the product version (the catalogue's <c>version</c>, for example <c>K05</c>), or
    /// null when the catalogue has none.
    /// </summary>
    public string? Version { get; set; }

    /// <summary>
    /// Gets or sets which disk of a set this is (the catalogue's <c>diskNumber</c>), or null when not known.
    /// </summary>
    public int? DiskNumber { get; set; }

    /// <summary>
    /// Gets or sets how many disks the set has (the catalogue's <c>diskTotal</c>), or null when not known.
    /// </summary>
    public int? DiskTotal { get; set; }

    /// <summary>
    /// Gets or sets the number of pages on the disk (the catalogue's <c>totalPages</c>), or null when not known.
    /// </summary>
    public int? TotalPages { get; set; }

    /// <summary>
    /// Gets or sets how the disk boots (the catalogue's <c>bootFormat</c>: <c>none</c>, <c>bpun</c>,
    /// <c>binary</c>), or null when not known.
    /// </summary>
    public string? BootFormat { get; set; }

    /// <summary>
    /// Gets or sets the SINTRAN users on the disk (the catalogue's <c>ndfs.users</c>); empty when the
    /// catalogue lists none.
    /// </summary>
    public List<NdArchiveUser> Users { get; set; } = new List<NdArchiveUser>();

    /// <summary>
    /// Gets or sets the SINTRAN files on the disk (the catalogue's <c>ndfs.files</c>); empty when the
    /// catalogue lists none.
    /// </summary>
    public List<NdArchiveFile> Files { get; set; } = new List<NdArchiveFile>();

    /// <summary>
    /// Gets or sets who imaged the disk (the catalogue's <c>provenance.contributor</c>), or null.
    /// </summary>
    public string? Contributor { get; set; }

    /// <summary>
    /// Gets or sets the day the disk was imaged (the catalogue's <c>provenance.dateImaged</c>, as
    /// written there), or null.
    /// </summary>
    public string? DateImaged { get; set; }

    /// <summary>
    /// Gets or sets the label photos of this disk, as paths inside the archive
    /// (the catalogue's <c>storage.git.diskPhotos</c>).
    /// </summary>
    public List<string> DiskPhotos { get; set; } = new List<string>();

    /// <summary>
    /// Gets or sets the photos of the whole set the disk belongs to, as paths inside the archive
    /// (the catalogue's <c>storage.git.setPhotos</c>).
    /// </summary>
    public List<string> SetPhotos { get; set; } = new List<string>();
}

/// <summary>
/// One SINTRAN user on an archive disk, as the catalogue lists it.
/// </summary>
public sealed class NdArchiveUser
{
    /// <summary>
    /// Gets or sets the user name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the pages the user's files take, or null when not known.
    /// </summary>
    public int? PagesUsed { get; set; }
}

/// <summary>
/// One SINTRAN file on an archive disk, as the catalogue lists it.
/// </summary>
public sealed class NdArchiveFile
{
    /// <summary>
    /// Gets or sets the file name with its type, for example <c>COBOL-100-H03PRE:PROG</c>.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the file type, for example <c>PROG</c>, or null.
    /// </summary>
    public string? Type { get; set; }

    /// <summary>
    /// Gets or sets the pages the file takes, or null when not known.
    /// </summary>
    public int? Pages { get; set; }

    /// <summary>
    /// Gets or sets the file length in bytes, or null when not known.
    /// </summary>
    public long? Bytes { get; set; }

    /// <summary>
    /// Gets or sets the user who owns the file, or null.
    /// </summary>
    public string? User { get; set; }

    /// <summary>
    /// Gets or sets when the file was made, as the catalogue writes it (<c>dateCreatedStr</c>), or null.
    /// </summary>
    public string? Created { get; set; }

    /// <summary>
    /// Gets or sets when the file was last read, as the catalogue writes it (<c>lastDateReadStr</c>), or null.
    /// </summary>
    public string? LastRead { get; set; }

    /// <summary>
    /// Gets or sets when the file was last written, as the catalogue writes it (<c>lastDateWrittenStr</c>), or null.
    /// </summary>
    public string? LastWritten { get; set; }

    /// <summary>
    /// Gets or sets whether the file's checksum is right (the catalogue's <c>bpunValid</c>, given for
    /// BPUN files); null when the catalogue does not say.
    /// </summary>
    public bool? ChecksumValid { get; set; }
}

/// <summary>
/// Reads the Norsk Data software archive's catalogue, searches it, and fetches an image into the
/// image cache.
/// </summary>
/// <remarks>
/// <para>
/// The catalogue is <c>catalog/floppies.json</c> in the archive repository (branch <c>main</c>, checked
/// 2026-11-30): one entry per image with its <c>md5</c>, <c>id</c>, <c>volumeName</c>,
/// <c>productId</c>, <c>imageSizeBytes</c>, <c>type</c> and <c>storage.git.imagePath</c>. The image
/// name is taken from that path, so nothing about the folder layout is guessed.
/// </para>
/// <para>
/// MEASURED 2026-11-30 on <c>img-008d5872655b</c>: the catalogue MD5 (008d5872...) is the MD5 of the
/// UNPACKED image; the <c>.img.gz</c> file itself hashes to something else (80cf3b09...). So the
/// check is made on the unpacked bytes.
/// </para>
/// <para>
/// The HTTP layer is passed in, so tests run against a fake one.
/// </para>
/// </remarks>
public sealed class NdArchiveClient
{
    /// <summary>
    /// Where the archive's files are read from: the raw files of its main branch.
    /// </summary>
    public const string DefaultBaseAddress = "https://raw.githubusercontent.com/RetroCoreLabs/norskdata-software-archive/main/";

    /// <summary>
    /// The catalogue file, relative to the base address.
    /// </summary>
    public const string CataloguePath = "catalog/floppies.json";

    private readonly HttpClient _http;
    private readonly string _baseAddress;
    private readonly ImageCache _cache;
    private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
    private List<NdArchiveImage>? _catalogue;

    /// <summary>
    /// Initialises the client.
    /// </summary>
    /// <param name="http">
    /// The HTTP client to fetch with; a test passes one over a fake handler.
    /// </param>
    /// <param name="cache">
    /// Where downloaded images are kept, packed and unpacked.
    /// </param>
    /// <param name="baseAddress">
    /// The archive's base address, ending in <c>/</c>; null for <see cref="DefaultBaseAddress"/>.
    /// </param>
    public NdArchiveClient(HttpClient http, ImageCache cache, string? baseAddress = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _baseAddress = string.IsNullOrEmpty(baseAddress) ? DefaultBaseAddress : baseAddress;
        if (!_baseAddress.EndsWith('/'))
        {
            _baseAddress += "/";
        }
    }

    /// <summary>
    /// Gets the catalogue, reading it once.
    /// </summary>
    /// <param name="ct">
    /// Stops the download.
    /// </param>
    /// <returns>
    /// Every image in the catalogue.
    /// </returns>
    /// <exception cref="HttpRequestException">
    /// Thrown when the archive cannot be reached.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when the catalogue is not the JSON list it should be.
    /// </exception>
    public async Task<IReadOnlyList<NdArchiveImage>> GetCatalogueAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_catalogue == null)
            {
                string json = await _http.GetStringAsync(new Uri(_baseAddress + CataloguePath), ct).ConfigureAwait(false);
                _catalogue = Parse(json);
            }

            return _catalogue;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Searches the catalogue: every image whose id, pack name, image name or product holds the text,
    /// without regard to case.
    /// </summary>
    /// <param name="text">
    /// The text to look for; empty gives every image.
    /// </param>
    /// <param name="ct">
    /// Stops the download.
    /// </param>
    /// <returns>
    /// The matching images, in catalogue order.
    /// </returns>
    public async Task<IReadOnlyList<NdArchiveImage>> SearchAsync(string? text, CancellationToken ct = default)
    {
        IReadOnlyList<NdArchiveImage> all = await GetCatalogueAsync(ct).ConfigureAwait(false);
        string wanted = text == null ? string.Empty : text.Trim();
        List<NdArchiveImage> found = new List<NdArchiveImage>();
        for (int i = 0; i < all.Count; i++)
        {
            NdArchiveImage image = all[i];
            if (wanted.Length == 0
                || image.Id.Contains(wanted, StringComparison.OrdinalIgnoreCase)
                || image.PackName.Contains(wanted, StringComparison.OrdinalIgnoreCase)
                || image.ImageName.Contains(wanted, StringComparison.OrdinalIgnoreCase)
                || image.Product.Contains(wanted, StringComparison.OrdinalIgnoreCase))
            {
                found.Add(image);
            }
        }

        return found;
    }

    /// <summary>
    /// Finds an image by its MD5.
    /// </summary>
    /// <param name="md5">
    /// The MD5 the catalogue lists.
    /// </param>
    /// <param name="ct">
    /// Stops the download.
    /// </param>
    /// <returns>
    /// The image, or null when the catalogue has none with that MD5.
    /// </returns>
    public async Task<NdArchiveImage?> FindAsync(string md5, CancellationToken ct = default)
    {
        IReadOnlyList<NdArchiveImage> all = await GetCatalogueAsync(ct).ConfigureAwait(false);
        for (int i = 0; i < all.Count; i++)
        {
            if (string.Equals(all[i].Md5, md5, StringComparison.OrdinalIgnoreCase))
            {
                return all[i];
            }
        }

        return null;
    }

    /// <summary>
    /// Gets an image ready to serve: downloads its <c>.img.gz</c> the first time, unpacks it into the
    /// cache, and checks the unpacked bytes against the catalogue MD5.
    /// </summary>
    /// <param name="image">
    /// The image, from the catalogue.
    /// </param>
    /// <param name="ct">
    /// Stops the download.
    /// </param>
    /// <returns>
    /// The full path of the unpacked image in the cache.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// Thrown when the download is not valid gzip or its contents do not have the catalogue MD5;
    /// nothing is kept in that case.
    /// </exception>
    public async Task<string> FetchAsync(NdArchiveImage image, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        string target = _cache.PathFor(image.Md5);
        if (File.Exists(target))
        {
            return target;
        }

        if (string.IsNullOrEmpty(image.ImagePath) || image.ImagePath.Contains("..", StringComparison.Ordinal))
        {
            throw new InvalidDataException("The catalogue gives no usable path for image " + image.Md5 + ".");
        }

        Directory.CreateDirectory(_cache.Folder);
        string packed = Path.Combine(_cache.Folder, image.Md5.ToLowerInvariant() + ".download-" + Guid.NewGuid().ToString("N") + ".gz");
        try
        {
            using (Stream body = await _http.GetStreamAsync(new Uri(_baseAddress + image.ImagePath), ct).ConfigureAwait(false))
            using (FileStream file = new FileStream(packed, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await body.CopyToAsync(file, ct).ConfigureAwait(false);
            }

            string unpacked = _cache.Unpack(packed, image.Md5);
            string md5 = ImageCache.Md5Of(unpacked);
            if (!string.Equals(md5, image.Md5, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(unpacked);
                throw new InvalidDataException(
                    "The image downloaded for " + image.Md5 + " unpacks to MD5 " + md5 + "; it was not kept.");
            }

            return unpacked;
        }
        finally
        {
            if (File.Exists(packed))
            {
                File.Delete(packed);
            }
        }
    }

    /// <summary>
    /// Reads the catalogue JSON.
    /// </summary>
    /// <param name="json">
    /// The text of <c>catalog/floppies.json</c>.
    /// </param>
    /// <returns>
    /// The images.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// Thrown when the text is not a JSON list.
    /// </exception>
    public static List<NdArchiveImage> Parse(string json)
    {
        List<NdArchiveImage> images = new List<NdArchiveImage>();
        try
        {
            using (JsonDocument doc = JsonDocument.Parse(json))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    throw new InvalidDataException("The archive catalogue is not a list.");
                }

                int count = doc.RootElement.GetArrayLength();
                for (int i = 0; i < count; i++)
                {
                    JsonElement e = doc.RootElement[i];
                    string md5 = Text(e, "md5");
                    if (md5.Length == 0)
                    {
                        continue;
                    }

                    string imagePath = string.Empty;
                    if (e.TryGetProperty("storage", out JsonElement storage) && storage.ValueKind == JsonValueKind.Object
                        && storage.TryGetProperty("git", out JsonElement git) && git.ValueKind == JsonValueKind.Object)
                    {
                        imagePath = Text(git, "imagePath");
                    }

                    string name = Path.GetFileName(imagePath);
                    if (name.EndsWith(".img.gz", StringComparison.OrdinalIgnoreCase))
                    {
                        name = name.Substring(0, name.Length - ".img.gz".Length);
                    }

                    long size = 0;
                    if (e.TryGetProperty("imageSizeBytes", out JsonElement sizeElement) && sizeElement.ValueKind == JsonValueKind.Number)
                    {
                        size = sizeElement.GetInt64();
                    }

                    NdArchiveImage image = new NdArchiveImage
                    {
                        Md5 = md5.ToLowerInvariant(),
                        Id = Text(e, "id"),
                        PackName = Text(e, "volumeName"),
                        ImageName = name,
                        Product = Text(e, "productId"),
                        SizeBytes = size,
                        Kind = Text(e, "type"),
                        ImagePath = imagePath,
                        Version = TextOrNull(e, "version"),
                        DiskNumber = IntOrNull(e, "diskNumber"),
                        DiskTotal = IntOrNull(e, "diskTotal"),
                        TotalPages = IntOrNull(e, "totalPages"),
                        BootFormat = TextOrNull(e, "bootFormat"),
                    };
                    ReadDetails(e, image);
                    images.Add(image);
                }
            }
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The archive catalogue is not valid JSON: " + ex.Message, ex);
        }

        return images;
    }

    /// <summary>
    /// Gives the web address of a file inside the archive, such as a label photo: the base address and
    /// the path, with each part of the path escaped (archive names hold spaces and ampersands).
    /// </summary>
    /// <param name="archivePath">
    /// The path inside the archive, as the catalogue gives it.
    /// </param>
    /// <returns>
    /// The full address.
    /// </returns>
    public string UrlFor(string archivePath)
    {
        ArgumentNullException.ThrowIfNull(archivePath);
        string[] parts = archivePath.Split('/');
        System.Text.StringBuilder sb = new System.Text.StringBuilder(_baseAddress, _baseAddress.Length + archivePath.Length + 16);
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0)
            {
                sb.Append('/');
            }

            sb.Append(Uri.EscapeDataString(parts[i]));
        }

        return sb.ToString();
    }

    // The users, files, provenance and photos of one catalogue entry. A missing or null part leaves
    // the lists empty and the values null: the catalogue has many entries without them.
    private static void ReadDetails(JsonElement e, NdArchiveImage image)
    {
        if (e.TryGetProperty("ndfs", out JsonElement ndfs) && ndfs.ValueKind == JsonValueKind.Object)
        {
            if (ndfs.TryGetProperty("users", out JsonElement users) && users.ValueKind == JsonValueKind.Array)
            {
                int count = users.GetArrayLength();
                for (int i = 0; i < count; i++)
                {
                    JsonElement u = users[i];
                    image.Users.Add(new NdArchiveUser { Name = Text(u, "name"), PagesUsed = IntOrNull(u, "pagesUsed") });
                }
            }

            if (ndfs.TryGetProperty("files", out JsonElement files) && files.ValueKind == JsonValueKind.Array)
            {
                int count = files.GetArrayLength();
                for (int i = 0; i < count; i++)
                {
                    JsonElement f = files[i];
                    bool? valid = null;
                    if (f.TryGetProperty("bpunValid", out JsonElement v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False))
                    {
                        valid = v.GetBoolean();
                    }

                    long? bytes = null;
                    if (f.TryGetProperty("bytes", out JsonElement b) && b.ValueKind == JsonValueKind.Number)
                    {
                        bytes = b.GetInt64();
                    }

                    image.Files.Add(new NdArchiveFile
                    {
                        Name = Text(f, "name"),
                        Type = TextOrNull(f, "type"),
                        Pages = IntOrNull(f, "pages"),
                        Bytes = bytes,
                        User = TextOrNull(f, "userName"),
                        Created = TextOrNull(f, "dateCreatedStr"),
                        LastRead = TextOrNull(f, "lastDateReadStr"),
                        LastWritten = TextOrNull(f, "lastDateWrittenStr"),
                        ChecksumValid = valid,
                    });
                }
            }
        }

        if (e.TryGetProperty("provenance", out JsonElement provenance) && provenance.ValueKind == JsonValueKind.Object)
        {
            image.Contributor = TextOrNull(provenance, "contributor");
            image.DateImaged = TextOrNull(provenance, "dateImaged");
        }

        if (e.TryGetProperty("storage", out JsonElement storage) && storage.ValueKind == JsonValueKind.Object
            && storage.TryGetProperty("git", out JsonElement git) && git.ValueKind == JsonValueKind.Object)
        {
            ReadTexts(git, "diskPhotos", image.DiskPhotos);
            ReadTexts(git, "setPhotos", image.SetPhotos);
        }
    }

    private static void ReadTexts(JsonElement e, string name, List<string> into)
    {
        if (e.TryGetProperty(name, out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            int count = list.GetArrayLength();
            for (int i = 0; i < count; i++)
            {
                JsonElement item = list[i];
                if (item.ValueKind == JsonValueKind.String)
                {
                    string? text = item.GetString();
                    if (!string.IsNullOrEmpty(text))
                    {
                        into.Add(text);
                    }
                }
            }
        }
    }

    private static string? TextOrNull(JsonElement e, string name)
    {
        if (e.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    private static int? IntOrNull(JsonElement e, string name)
    {
        if (e.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number))
        {
            return number;
        }

        return null;
    }

    private static string Text(JsonElement e, string name)
    {
        if (e.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString() ?? string.Empty;
        }

        return string.Empty;
    }
}
