//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Storage.Ndfs.FileSystems
{
    /// <summary>
    /// Where a user's new object block goes in the object file.
    /// </summary>
    public enum NdfsObjectBlockPlacement
    {
        /// <summary>
        /// The default, as SINTRAN K and L place it: block b of user u at object-file pages b*2048 + u*8 .. +7
        /// (index group 4b + u/64).
        /// </summary>
        /// <remarks>
        /// Measured on SINTRAN (OBG7, OBG13 on L; OBGK1 on K) and read in the carve
        /// (ROBJE 055607B-055611B, COBJE 061502B). No SINTRAN routine moves a block.
        /// </remarks>
        Sintran = 0,

        /// <summary>
        /// The older rule of this library: the first higher group of 512 pages whose slot is free and is not another
        /// user's home (block n at pages n*512 + u*8 when nothing is in the way).
        /// </summary>
        /// <remarks>
        /// NOT what SINTRAN K or L does (measured OBGK1, nd-lang 8b9885d22). SINTRAN K does not see a block-1 file
        /// placed this way (OBGK2). Kept as an option nothing uses by default.
        /// </remarks>
        KRecord = 1,
    }
}
