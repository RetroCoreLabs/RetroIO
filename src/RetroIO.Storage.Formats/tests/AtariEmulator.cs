//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Diagnostics;
using System.IO;
using System.Text;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// The emulator Hatari with EmuTOS, for tests that let an Atari ST use a disk.
    /// </summary>
    internal static class AtariEmulator
    {
        /// <summary>
        /// Skips the test when the emulator is not on this computer.
        /// </summary>
        internal static void Require()
        {
            OutsideProgram.FromVariable("HATARI");
            OutsideProgram.FromVariable("EMUTOS");
        }

        /// <summary>
        /// Starts the Atari, which runs the programs in the folder AUTO of its disk, and stops it after 24 seconds of its own time:
        /// about 5 here.
        /// </summary>
        /// <param name="folder">
        /// A folder for the settings.
        /// </param>
        /// <param name="disk">
        /// The options that put the disk in.
        /// </param>
        /// <returns>
        /// What the emulator said.
        /// </returns>
        internal static string Run(string folder, params string[] disk)
        {
            // Hatari writes a changed floppy into its file only when it ends by itself. After 1200 pictures its debugger stops the Atari
            // and reads a command from the input, where the q to end waits.
            File.WriteAllText(Path.Combine(folder, "start.ini"), "b VBL > 1200 :once\n");
            ProcessStartInfo start = new ProcessStartInfo(OutsideProgram.FromVariable("HATARI")) { WorkingDirectory = folder };
            start.Environment["HOME"] = folder; // not the settings of the user
            start.Environment["SDL_VIDEODRIVER"] = "dummy";
            start.Environment["SDL_AUDIODRIVER"] = "dummy";
            string[] arguments =
            {
                "--machine", "ste", "--tos", OutsideProgram.FromVariable("EMUTOS"), "--sound", "off", "--fast-forward", "on",
                "--confirm-quit", "off", "--parse", Path.Combine(folder, "start.ini"),
            };
            for (int i = 0; i < arguments.Length + disk.Length; i++)
            {
                start.ArgumentList.Add(i < arguments.Length ? arguments[i] : disk[i - arguments.Length]);
            }

            return OutsideProgram.Run(start, 60_000, "q\n").Output;
        }

        /// <summary>
        /// Makes a program that copies a file: Fopen, Fread, Fcreate, Fwrite, Fclose, Pterm0. The numbers are those of GEMDOS (trap #1).
        /// </summary>
        /// <param name="length">
        /// The length of the file.
        /// </param>
        /// <param name="from">
        /// The file. Without a drive it is on the one the Atari started from.
        /// </param>
        /// <param name="to">
        /// The copy.
        /// </param>
        /// <returns>
        /// The program.
        /// </returns>
        internal static byte[] CopyProgram(int length, string from, string to)
        {
            const int Input = -1;
            const int Output = -2;
            const int Buffer = -3;
            int[] words =
            {
                0x3F3C, 0, 0x487A, Input, 0x3F3C, 0x3D, 0x4E41, 0x508F, 0x3C00,                      // d6 = Fopen(input, read)
                0x487A, Buffer, 0x2F3C, length >> 16, length & 0xFFFF, 0x3F06, 0x3F3C, 0x3F, 0x4E41, // Fread(d6, length, buffer)
                0x4FEF, 12, 0x2A00,                                                                  // d5 = what it read
                0x3F3C, 0, 0x487A, Output, 0x3F3C, 0x3C, 0x4E41, 0x508F, 0x3E00,                     // d7 = Fcreate(output, 0)
                0x487A, Buffer, 0x2F05, 0x3F07, 0x3F3C, 0x40, 0x4E41, 0x4FEF, 12,                    // Fwrite(d7, d5, buffer)
                0x3F07, 0x3F3C, 0x3E, 0x4E41, 0x588F, 0x4267, 0x4E41,                                // Fclose(d7), Pterm0
            };
            byte[] names = Encoding.ASCII.GetBytes(from + "\0" + to + "\0" + ((from.Length + to.Length) % 2 != 0 ? "\0" : string.Empty));
            int code = words.Length * 2;
            byte[] program = new byte[28 + code + names.Length];
            Word(program, 0, 0x601A);
            Word(program, 4, code + names.Length);
            Word(program, 12, length); // memory for the buffer, behind the program
            Word(program, 26, 1);      // no addresses to change
            for (int i = 0; i < words.Length; i++)
            {
                // An address in these instructions counts from the word it stands in.
                int target = words[i] == Input ? code : words[i] == Output ? code + from.Length + 1 : code + names.Length;
                Word(program, 28 + i * 2, words[i] < 0 ? target - i * 2 : words[i]);
            }

            names.CopyTo(program, 28 + code);
            return program;
        }

        private static void Word(byte[] data, int at, int value)
        {
            data[at] = (byte)(value >> 8);
            data[at + 1] = (byte)value;
        }
    }
}
