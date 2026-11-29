//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Econet.Client;

/// <summary>
/// The file server refused a request, with its own error number.
/// </summary>
public sealed class AunFileServerException : System.IO.IOException
{
  /// <summary>
  /// Creates the error.
  /// </summary>
  /// <param name="code">
  /// The return code from the reply (for example D6h Not found).
  /// </param>
  /// <param name="message">
  /// What was asked and the server's text.
  /// </param>
  public AunFileServerException(byte code, string message)
    : base(message)
  {
    Code = code;
  }

  /// <summary>
  /// Gets the return code from the reply.
  /// </summary>
  public byte Code { get; }
}
