//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Tools.XmsgSync
{
    /// <summary>
    /// Where one file-server conversation goes: the machine, the user whose directory it is, and the file.
    /// </summary>
    /// <remarks>
    /// <para><b>Ported, not invented</b></para>
    /// The defaults are the ones RetroIO's frame-level clients use (<c>FaFileEndpoint</c>, <c>FaWriteTarget</c> and
    /// <c>FaReadSource</c> in RetroIO.Protocols.Xmsg.Servers), which are what the captured clients sent. This program
    /// does not use those classes because they carry a node number and a wire port, and a program on the program port
    /// has neither: the node finds the machine by its name.
    /// <para><b>The file name is the machine's own, without machine or user</b></para>
    /// The captured requests send <c>BIGPSH3:TXT</c>, never <c>D102(SYSTEM)."BIGPSH3:TXT"</c>: the conversation is
    /// already addressed to that machine, and the user travels in the reserve request (<c>FaFileEndpoint</c> remarks).
    /// </remarks>
    public sealed class FaTarget
    {
        /// <summary>
        /// The most characters the open request's string can carry, the name and two more included.
        /// </summary>
        /// <remarks>
        /// <c>FaWriteTarget.MaxOpenFieldLength</c> and <c>FaReadSource.MaxOpenFieldLength</c>: 127. A read sends the
        /// name, an apostrophe and one suffix character; a write sends the name, an apostrophe and the access letter.
        /// </remarks>
        public const int MaxOpenFieldLength = 127;

        /// <summary>
        /// Initializes a new instance of the <see cref="FaTarget"/> class.
        /// </summary>
        /// <param name="machine">
        /// The SINTRAN machine's name as the node knows it, for example <c>D100</c>. It goes into the connect letter:
        /// XROUT looks the file server up under the machine it is asked for, never under the sender's own name
        /// (measured 2026-08-09, <c>FaConnectLetter</c> remarks).
        /// </param>
        /// <param name="user">
        /// The SINTRAN user whose directory the file is in.
        /// </param>
        /// <param name="fileName">
        /// The file as that machine names it, such as <c>CHAT:PLNC</c>. For a push it is quoted when the file is
        /// being created (see <see cref="FaPushTransfer"/>).
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when an argument is null.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when the machine, the user or the file name is empty, or the file name will not fit the open request.
        /// </exception>
        public FaTarget(string machine, string user, string fileName)
        {
            if (machine == null)
            {
                throw new ArgumentNullException(nameof(machine));
            }

            if (user == null)
            {
                throw new ArgumentNullException(nameof(user));
            }

            if (fileName == null)
            {
                throw new ArgumentNullException(nameof(fileName));
            }

            if (machine.Length == 0)
            {
                throw new ArgumentException("The machine name cannot be empty.", nameof(machine));
            }

            if (user.Length == 0)
            {
                throw new ArgumentException("The SINTRAN user cannot be empty.", nameof(user));
            }

            if (fileName.Length == 0)
            {
                throw new ArgumentException("The file name cannot be empty.", nameof(fileName));
            }

            // Caught here rather than deep in the QFORM writer, whose message is about encodings. The same check
            // and the same advice as FaWriteTarget and FaReadSource.
            if (fileName.Length + 2 > MaxOpenFieldLength)
            {
                throw new ArgumentException(
                    "'" + fileName + "' is " + fileName.Length + " characters; the open request carries at most "
                    + (MaxOpenFieldLength - 2) + ". If it looks like D100(SYSTEM).\"NAME:TYPE\", drop the machine and the "
                    + "user: the file server's wire carries the name as its own machine sees it.",
                    nameof(fileName));
            }

            Machine = machine.ToUpperInvariant();
            User = user.ToUpperInvariant();
            FileName = fileName.ToUpperInvariant();

            // The captured clients' values (FaFileEndpoint constructor). The conversation number is the asker's own
            // choice and only an opening value: the server's confirmation replaces it.
            Conversation = 0x0044;
            LetterEchoWord = 0x0002;
            LocalUser = "SYSTEM";
            BackgroundProgram = "BAK04";
        }

        /// <summary>
        /// Gets the machine's name, upper case.
        /// </summary>
        public string Machine { get; }

        /// <summary>
        /// Gets the SINTRAN user whose directory the file is in, upper case.
        /// </summary>
        /// <remarks>
        /// This decides where a file lands. Until 2026-08-24 nothing set it in the old sync and every push arrived in
        /// SYSTEM whatever the mapping said (<c>FaFileEndpoint.User</c> remarks).
        /// </remarks>
        public string User { get; }

        /// <summary>
        /// Gets the file name as the machine names it, upper case.
        /// </summary>
        public string FileName { get; }

        /// <summary>
        /// Gets or sets <see cref="User"/>'s password folded to one word (<c>SintranPassword.Encode</c>), or 0 for a
        /// user with none.
        /// </summary>
        /// <remarks>
        /// SINTRAN folds a password to one 16-bit word and only that travels; confirmed on the wire on 2026-07-29
        /// (<c>FaFileEndpoint.PasswordWord</c> remarks). A wrong word is answered WRONG PASSWORD.
        /// </remarks>
        public ushort PasswordWord { get; set; }

        /// <summary>
        /// Gets or sets the user the reserve request says is asking: field 3, beside the background program.
        /// </summary>
        public string LocalUser { get; set; }

        /// <summary>
        /// Gets or sets the background program name the reserve request carries: <c>BAK04</c> in the captured write,
        /// <c>BAK05</c> in the captured read (<c>FaFileEndpoint.BackgroundProgram</c> remarks).
        /// </summary>
        public string BackgroundProgram { get; set; }

        /// <summary>
        /// Gets or sets the conversation number the requests carry until the server's confirmation names its own.
        /// </summary>
        public ushort Conversation { get; set; }

        /// <summary>
        /// Gets or sets the word the connect letter carries for the server to echo; the server then stamps it on
        /// everything it sends. Not always 2: treating it as a constant hung a live terminal
        /// (<c>FaFileEndpoint.LetterEchoWord</c> remarks).
        /// </summary>
        public ushort LetterEchoWord { get; set; }
    }
}
