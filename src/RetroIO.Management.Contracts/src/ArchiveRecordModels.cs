//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.ComponentModel;

namespace RetroIO.Management.Contracts;

/// <summary>
/// Everything the Norsk Data archive's catalogue says about one disk image.
/// </summary>
/// <remarks>
/// Each property carries a <see cref="DescriptionAttribute"/> with the text the admin page shows next to it.
/// </remarks>
public class ArchiveRecordDto
{
    /// <summary>
    /// Gets or sets the image's MD5.
    /// </summary>
    [Description("The MD5 checksum of the unpacked image, in lower-case hexadecimal. It is the image's key in the archive.")]
    public string Md5 { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the catalogue's own id.
    /// </summary>
    [Description("The archive catalogue's own id for the image, for example img-008d5872655b.")]
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the volume name.
    /// </summary>
    [Description("The pack name written on the disk itself, for example ND-COBOL. Empty when the disk has none.")]
    public string VolumeName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the image file name.
    /// </summary>
    [Description("The image's file name in the archive, without .img.gz.")]
    public string ImageName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the product.
    /// </summary>
    [Description("The Norsk Data product number the disk belongs to, for example ND-250306. Empty when the catalogue names none.")]
    public string Product { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the version.
    /// </summary>
    [Description("The product version, for example K05. Empty when the catalogue does not say.")]
    public string? Version { get; set; }

    /// <summary>
    /// Gets or sets which disk of the set this is.
    /// </summary>
    [Description("Which disk of a set this is, counting from 1. Empty when the catalogue does not say.")]
    public int? DiskNumber { get; set; }

    /// <summary>
    /// Gets or sets how many disks the set has.
    /// </summary>
    [Description("How many disks the set has. Empty when the catalogue does not say.")]
    public int? DiskTotal { get; set; }

    /// <summary>
    /// Gets or sets the image size.
    /// </summary>
    [Description("The size of the unpacked image in bytes.")]
    public long SizeBytes { get; set; }

    /// <summary>
    /// Gets or sets the page count.
    /// </summary>
    [Description("The number of SINTRAN pages on the disk (one page is 2048 bytes). Empty when the catalogue does not say.")]
    public int? TotalPages { get; set; }

    /// <summary>
    /// Gets or sets the boot format.
    /// </summary>
    [Description("How the disk can be started from: none (it cannot), bpun (a BPUN boot program) or binary. Empty when the catalogue does not say.")]
    public string? BootFormat { get; set; }

    /// <summary>
    /// Gets or sets the kind of medium.
    /// </summary>
    [Description("The kind of medium, for example floppy.")]
    public string Kind { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the SINTRAN users.
    /// </summary>
    [Description("The SINTRAN users on the disk and the pages each one's files take. Empty when the catalogue lists none.")]
    public List<NdfsUserDto> Users { get; set; } = new List<NdfsUserDto>();

    /// <summary>
    /// Gets or sets the SINTRAN files.
    /// </summary>
    [Description("The SINTRAN files on the disk. Empty when the catalogue lists none (a disk that is not a SINTRAN file system).")]
    public List<NdfsFileDto> Files { get; set; } = new List<NdfsFileDto>();

    /// <summary>
    /// Gets or sets who imaged the disk.
    /// </summary>
    [Description("The person who read the disk into the image. Empty when not known.")]
    public string? Contributor { get; set; }

    /// <summary>
    /// Gets or sets when the disk was imaged.
    /// </summary>
    [Description("The day the disk was read into the image, as the catalogue writes it (year-month-day). Empty when not known.")]
    public string? DateImaged { get; set; }

    /// <summary>
    /// Gets or sets the label photos of this disk.
    /// </summary>
    [Description("Web addresses of photos of this disk's label, straight from the archive on GitHub. Empty when there are none.")]
    public List<string> DiskPhotoUrls { get; set; } = new List<string>();

    /// <summary>
    /// Gets or sets the photos of the set.
    /// </summary>
    [Description("Web addresses of photos of the whole set of disks this one belongs to, straight from the archive on GitHub. Empty when there are none.")]
    public List<string> SetPhotoUrls { get; set; } = new List<string>();
}

/// <summary>
/// One SINTRAN user on a disk.
/// </summary>
public class NdfsUserDto
{
    /// <summary>
    /// Gets or sets the user name.
    /// </summary>
    [Description("The SINTRAN user name.")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the pages used.
    /// </summary>
    [Description("The pages this user's files take (one page is 2048 bytes). Empty when not known.")]
    public int? PagesUsed { get; set; }
}

/// <summary>
/// One SINTRAN file on a disk or a pack.
/// </summary>
public class NdfsFileDto
{
    /// <summary>
    /// Gets or sets the file name.
    /// </summary>
    [Description("The file name with its type, for example HELLO:SYMB. Send this, with the user, to read the file.")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the file type.
    /// </summary>
    [Description("The file type, the part after the colon, for example SYMB or PROG. Empty when the file has none.")]
    public string? Type { get; set; }

    /// <summary>
    /// Gets or sets the pages.
    /// </summary>
    [Description("The pages the file takes (one page is 2048 bytes). For a mounted pack it is worked out from the size. Empty when not known.")]
    public int? Pages { get; set; }

    /// <summary>
    /// Gets or sets the size in bytes.
    /// </summary>
    [Description("The file length in bytes. Empty when not known.")]
    public long? Bytes { get; set; }

    /// <summary>
    /// Gets or sets the owner.
    /// </summary>
    [Description("The SINTRAN user who owns the file. Send this, with the name, to read the file.")]
    public string? User { get; set; }

    /// <summary>
    /// Gets or sets when the file was made.
    /// </summary>
    [Description("When the file was made, as year-month-day hour:minute:second. Empty when not known (a mounted pack does not give it).")]
    public string? Created { get; set; }

    /// <summary>
    /// Gets or sets when the file was last read.
    /// </summary>
    [Description("When the file was last read, as year-month-day hour:minute:second. Empty when not known (a mounted pack does not give it).")]
    public string? LastRead { get; set; }

    /// <summary>
    /// Gets or sets when the file was last written.
    /// </summary>
    [Description("When the file was last written, as year-month-day hour:minute:second. For the archive it is the time on the disk; for a mounted pack it is UTC as the storage gives it. Empty when not known.")]
    public string? LastWritten { get; set; }

    /// <summary>
    /// Gets or sets whether the checksum is right.
    /// </summary>
    [Description("Whether the file's checksum is right: the archive checks it for BPUN boot files. Empty when not checked.")]
    public bool? ChecksumValid { get; set; }
}

/// <summary>
/// The bytes of one file, read from an archive disk or a mounted pack.
/// </summary>
public class FileContentDto
{
    /// <summary>
    /// The largest file that is read, in bytes (4 MiB). A larger file is refused with 413.
    /// </summary>
    public const long MaxBytes = 4L * 1024 * 1024;

    /// <summary>
    /// Gets or sets the user.
    /// </summary>
    [Description("The SINTRAN user the file belongs to.")]
    public string User { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the file name.
    /// </summary>
    [Description("The file name with its type, for example HELLO:SYMB.")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the size.
    /// </summary>
    [Description("The number of bytes read.")]
    public long Size { get; set; }

    /// <summary>
    /// Gets or sets the bytes.
    /// </summary>
    [Description("The whole file, sent as base64 text in JSON. Files over 4 MiB (4194304 bytes) are refused with status 413 and not sent.")]
    public byte[] Bytes { get; set; } = System.Array.Empty<byte>();
}
