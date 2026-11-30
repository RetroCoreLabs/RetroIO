//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Econet.Client;

/// <summary>
/// One catalogue entry returned by an Econet examine operation.
/// </summary>
public sealed class AunDirectoryEntry
{
  /// <summary>
  /// Gets the name of the entry.
  /// </summary>
  public string Name { get; init; } = string.Empty;
  /// <summary>
  /// Gets a value indicating whether the entry is a directory.
  /// </summary>
  public bool IsDirectory { get; init; }
  /// <summary>
  /// Gets the size of the entry in bytes.
  /// </summary>
  public long Size { get; init; }
  /// <summary>
  /// Gets the access byte as the server sent it: b0 others read, b1 others write, b2 owner read,
  /// b3 owner write, b4 locked, b5 directory (RISC OS PRM volume 2, chapter 48; b0 to b4 measured
  /// on Acorn's Level 3 file server 1.25, b5 not yet).
  /// </summary>
  public byte Access { get; init; }
  /// <summary>
  /// Gets the load address.
  /// </summary>
  public uint LoadAddress { get; init; }
  /// <summary>
  /// Gets the execute address.
  /// </summary>
  public uint ExecAddress { get; init; }
}
