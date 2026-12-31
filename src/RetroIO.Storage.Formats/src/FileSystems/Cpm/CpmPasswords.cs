//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Text;

namespace RetroIO.Storage.Formats.FileSystems.Cpm
{
    /// <summary>
    /// What a CP/M 3 file password protects: the top three bits of byte 12 of its password entry.
    /// </summary>
    /// <remarks>
    /// The values are the ones SET writes (SET.PLM: READ 80h, WRITE 40h, DELETE 20h), and the CP/M 3
    /// Programmer's Guide (table 2-4) says what each means: read protection needs the password to read,
    /// write or delete the file; write protection lets it be read but not changed; delete protection
    /// only guards delete, rename and attribute changes.
    /// </remarks>
    public enum CpmPasswordMode
    {
        /// <summary>
        /// No password.
        /// </summary>
        None = 0,

        /// <summary>
        /// The password is needed to delete, rename or change the attributes of the file.
        /// </summary>
        Delete = 0x20,

        /// <summary>
        /// The password is needed to change the file; it can be read without one.
        /// </summary>
        Write = 0x40,

        /// <summary>
        /// The password is needed to read the file, and so to change it.
        /// </summary>
        Read = 0x80,
    }

    /// <summary>
    /// Scrambles and unscrambles the 8-byte CP/M 3 password field.
    /// </summary>
    /// <remarks>
    /// <para>
    /// From Digital Research's CP/M 3 source (BDOS30.ASM, set$pw and cmp$pw): the password is padded
    /// with spaces to 8 bytes; the key is the sum of those 8 bytes, low byte only, and goes in byte 13
    /// of the entry; the bytes are stored backwards in bytes 16 to 23 (the first character in byte
    /// 23), each XORed with the key. The same field is used by a file's password entry and by the disk
    /// label. It is a scramble, not encryption: the key is stored beside it, so it is undone here to
    /// show the password.
    /// </para>
    /// <para>
    /// Checked on two real Amstrad disks (a PCW and a CPC data-format disk) protected when they were made (The Living Daylights,
    /// password CHARLIE, and a dental practice program, 100564), byte for byte.
    /// </para>
    /// </remarks>
    internal static class CpmPasswords
    {
        public const int KeyOffset = 13;
        public const int FieldOffset = 16;
        public const int Length = 8;

        // The password in an entry, or null when the field is blank (spaces or zeros, as cmp$pw
        // treats it).
        public static string? Read(byte[] entry, int at)
        {
            byte key = entry[at + KeyOffset];
            Span<byte> plain = stackalloc byte[Length];
            bool blank = true;
            for (int i = 0; i < Length; i++)
            {
                byte b = (byte)(entry[at + FieldOffset + Length - 1 - i] ^ key);
                plain[i] = b;
                if (b != 0x20 && b != 0)
                {
                    blank = false;
                }
            }

            if (blank)
            {
                return null;
            }

            int end = Length;
            while (end > 0 && (plain[end - 1] == 0x20 || plain[end - 1] == 0))
            {
                end--;
            }

            return Encoding.ASCII.GetString(plain.Slice(0, end));
        }

        // Writes the key and the scrambled field; null or empty stores a blank field (all spaces,
        // key 0, which is what set$pw stores for a blank password).
        public static void Write(byte[] entry, int at, string? password)
        {
            Span<byte> plain = stackalloc byte[Length];
            Encode(password, plain);
            int key = 0;
            for (int i = 0; i < Length; i++)
            {
                key += plain[i];
            }

            byte k = (byte)key;
            entry[at + KeyOffset] = k;
            for (int i = 0; i < Length; i++)
            {
                entry[at + FieldOffset + Length - 1 - i] = (byte)(plain[i] ^ k);
            }
        }

        // The 8 password bytes: upper case (SET makes a typed password upper case, CP/M Plus User's
        // Guide, SET), padded with spaces. The characters refused are those a file name refuses, the
        // ones CP/M's command line treats as separators, so a password set here can be typed at
        // CP/M; the BDOS itself stores any byte (this limit is RetroIO's choice, not read in DR's
        // source).
        public static void Encode(string? password, Span<byte> plain)
        {
            plain.Fill(0x20);
            if (string.IsNullOrEmpty(password))
            {
                return;
            }

            string upper = password.ToUpperInvariant();
            if (upper.Length > Length)
            {
                throw new ArgumentException("A CP/M 3 password is at most 8 characters: " + password, nameof(password));
            }

            for (int i = 0; i < upper.Length; i++)
            {
                char c = upper[i];
                if (c <= ' ' || c > '~' || "<>.,;:=?*[]".IndexOf(c) >= 0)
                {
                    throw new ArgumentException("'" + c + "' is not allowed in a CP/M 3 password: " + password, nameof(password));
                }

                plain[i] = (byte)c;
            }
        }
    }
}
