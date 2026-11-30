//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Identity
{
    /// <summary>
    /// The SINTRAN III password word: the 16-bit word SINTRAN stores for a password and a COSMOS
    /// client sends instead of the password text.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The fold: start at 0; for each character, upper-case it when it is a to z (nothing else
    /// changes), then the word becomes (the word rotated left by 3 within 16 bits) plus the
    /// character, kept to 16 bits. Carved from the L-VSX-500 SINTRAN command processor (segment
    /// S3CP, routine LOGIN), checked against stored user-table words, and seen on the wire in a
    /// COSMOS file-access request (NDInsight, SINTRAN/XMSG/DOC/XMSG-FA-ACCESS-PASSWORD-ON-THE-WIRE-2026-07-29.md
    /// and tools/sintran-segment-carver/versions/L-VSX-500/re/PASSWORD-ALGORITHM.md).
    /// </para>
    /// <para>
    /// No 7-bit mask is applied. The fold loop in the disassembly adds the character unmasked;
    /// whether the character read routine strips bit 7 is NOT proven, because that routine could not
    /// be carved. It only matters for characters above 127.
    /// </para>
    /// <para>
    /// The same fold is <c>RetroIO.Protocols.Xmsg.Api.SintranPassword.Encode</c>, which this package
    /// cannot reference; both are tested with the same measured words.
    /// </para>
    /// <para>
    /// The word is not a secure hash: it is case-insensitive, has no salt, and anyone who sees it can
    /// log in with it. It is kept only because a COSMOS client sends nothing else.
    /// </para>
    /// </remarks>
    public static class SintranPasswordWord
    {
        /// <summary>
        /// Folds a password into its SINTRAN word.
        /// </summary>
        /// <param name="password">
        /// The password as typed; null or empty gives 0.
        /// </param>
        /// <returns>
        /// The 16-bit word.
        /// </returns>
        public static ushort Fold(string? password)
        {
            if (string.IsNullOrEmpty(password))
            {
                return 0;
            }

            int word = 0;
            for (int i = 0; i < password.Length; i++)
            {
                int character = password[i];

                // Only a to z are upper-cased; digits and signs go in as they are.
                if (character >= 'a' && character <= 'z')
                {
                    character -= 32;
                }

                word = ((word << 3) | (word >> 13)) & 0xFFFF;
                word = (word + character) & 0xFFFF;
            }

            return (ushort)word;
        }
    }
}
