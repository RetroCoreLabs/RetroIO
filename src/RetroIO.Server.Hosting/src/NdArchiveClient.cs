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

                    images.Add(new NdArchiveImage
                    {
                        Md5 = md5.ToLowerInvariant(),
                        Id = Text(e, "id"),
                        PackName = Text(e, "volumeName"),
                        ImageName = name,
                        Product = Text(e, "productId"),
                        SizeBytes = size,
                        Kind = Text(e, "type"),
                        ImagePath = imagePath,
                    });
                }
            }
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The archive catalogue is not valid JSON: " + ex.Message, ex);
        }

        return images;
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
