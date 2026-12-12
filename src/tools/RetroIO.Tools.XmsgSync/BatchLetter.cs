//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Diagnostics;
using System.Threading;

using RetroIO.Protocols.Xmsg;
using RetroIO.Protocols.Xmsg.Api;

namespace RetroIO.Tools.XmsgSync
{
    /// <summary>
    /// Sends one APPEND-REMOTE-BATCH letter to <c>*XFTRA</c> on a machine, and shows every answer that comes back.
    /// </summary>
    /// <remarks>
    /// <para><b>A port of xmsgrunner's AppendRemoteBatchRun</b></para>
    /// The letter is RetroIO's <c>XftraRequests.AppendRemoteBatch</c>, built against a captured letter between two
    /// SINTRAN machines and compared byte for byte (<c>DOC/XMSG-APPEND-REMOTE-BATCH-CAPTURED-2026-07-31.md</c>), with
    /// serial <c>1B</c>, user, input and output file, and no password, as the old run sent it. Its parameters ride
    /// inside the letter header, which is why the node needs the <c>letter-parameters</c> feature.
    /// <para><b>What a good answer is</b></para>
    /// Not necessarily success: the captured exchange ended in NO SUCH FILE NAME from the far side, and that proves the
    /// letter arrived, was understood and acted on. Silence is the failure to worry about. What an answer to US looks
    /// like is NOT known (the capture is between two SINTRAN machines), so everything that arrives is shown, undecoded.
    /// </remarks>
    public sealed class BatchLetter
    {
        /// <summary>
        /// The batch output file when none is given; the old run's default.
        /// </summary>
        public const string DefaultOutputFile = "ARBOUT:SYMB";

        /// <summary>
        /// The serial the letter carries; the capture used <c>1B</c>.
        /// </summary>
        public const byte Serial = 0x1B;

        private readonly IXmsgKernel _kernel;
        private readonly ParameterLetterSender _letters;
        private readonly string _machine;
        private readonly byte[] _parameters;

        /// <summary>
        /// Initializes a new instance of the <see cref="BatchLetter"/> class.
        /// </summary>
        /// <param name="kernel">
        /// The XMSG calls, carried to the node.
        /// </param>
        /// <param name="letters">
        /// Sends a letter with parameters in its header (<c>RemoteXroutNames.SendLetter</c>).
        /// </param>
        /// <param name="machine">
        /// The machine's name.
        /// </param>
        /// <param name="user">
        /// The user the batch job runs as.
        /// </param>
        /// <param name="inputFile">
        /// The batch job file, as the machine names it.
        /// </param>
        /// <param name="outputFile">
        /// The file the batch listing goes to, as the machine names it.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when an argument is null.
        /// </exception>
        public BatchLetter(IXmsgKernel kernel, ParameterLetterSender letters, string machine, string user, string inputFile, string outputFile)
        {
            _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
            _letters = letters ?? throw new ArgumentNullException(nameof(letters));
            _machine = machine ?? throw new ArgumentNullException(nameof(machine));
            _parameters = ParametersOf(Serial, machine, user, inputFile, outputFile);
            Machine = machine;
            User = user;
            InputFile = inputFile;
            OutputFile = outputFile;
        }

        /// <summary>
        /// Sends a letter with parameters in its header.
        /// </summary>
        /// <param name="name">
        /// The name on that machine.
        /// </param>
        /// <param name="system">
        /// The machine's name.
        /// </param>
        /// <param name="serial">
        /// The serial.
        /// </param>
        /// <param name="sender">
        /// The sending port.
        /// </param>
        /// <param name="parameters">
        /// The parameter blocks for the header.
        /// </param>
        /// <param name="data">
        /// The data after the header.
        /// </param>
        /// <returns>
        /// The node's XROUT status.
        /// </returns>
        public delegate XroutError ParameterLetterSender(
            string name, string system, byte serial, XmsgMagicNumber sender, ReadOnlySpan<byte> parameters, ReadOnlySpan<byte> data);

        /// <summary>
        /// Gets or sets where the lines go.
        /// </summary>
        public FaProgramTransfer.LogLine? Log { get; set; }

        /// <summary>
        /// Gets the machine.
        /// </summary>
        public string Machine { get; }

        /// <summary>
        /// Gets the user.
        /// </summary>
        public string User { get; }

        /// <summary>
        /// Gets the input file.
        /// </summary>
        public string InputFile { get; }

        /// <summary>
        /// Gets the output file.
        /// </summary>
        public string OutputFile { get; }

        /// <summary>
        /// Gets the number of answers that arrived.
        /// </summary>
        public int Answers { get; private set; }

        /// <summary>
        /// Gets the first answer that arrived, or an empty array.
        /// </summary>
        public byte[] FirstAnswer { get; private set; } = Array.Empty<byte>();

        /// <summary>
        /// Takes the parameter blocks out of RetroIO's own APPEND-REMOTE-BATCH letter: everything in its header after the
        /// server name and the system name.
        /// </summary>
        /// <param name="serial">
        /// The serial.
        /// </param>
        /// <param name="machine">
        /// The machine's name.
        /// </param>
        /// <param name="user">
        /// The user.
        /// </param>
        /// <param name="inputFile">
        /// The input file.
        /// </param>
        /// <param name="outputFile">
        /// The output file.
        /// </param>
        /// <returns>
        /// The parameter blocks.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the letter rebuilt from the blocks is not byte for byte the letter they were taken from.
        /// </exception>
        /// <remarks>
        /// Taken out of <c>XftraRequests.AppendRemoteBatch</c> rather than written again, so there is one builder of
        /// this letter. The node rebuilds the letter from the name, the system and these blocks
        /// (<c>XroutLetter.Build</c>); the check here proves the rebuilt letter is the captured shape.
        /// </remarks>
        public static byte[] ParametersOf(byte serial, string machine, string user, string inputFile, string outputFile)
        {
            byte[] whole = XftraRequests.AppendRemoteBatch(serial, machine, user, inputFile, outputFile, null).ToArray();
            byte[] plain = XroutLetter.Build(serial, XftraRequests.ServerName, machine, ReadOnlySpan<byte>.Empty);
            int from = plain.Length;
            int to = XroutLetter.UserDataOffset(whole);
            if (to < from || to > whole.Length)
            {
                throw new InvalidOperationException("The APPEND-REMOTE-BATCH letter's header is shorter than its name and system.");
            }

            byte[] parameters = new byte[to - from];
            Array.Copy(whole, from, parameters, 0, parameters.Length);
            byte[] rebuilt = XroutLetter.Build(serial, XftraRequests.ServerName, machine, parameters, new ReadOnlySpan<byte>(whole, to, whole.Length - to));
            if (!rebuilt.AsSpan().SequenceEqual(whole))
            {
                throw new InvalidOperationException("The letter rebuilt from the parameters is not the APPEND-REMOTE-BATCH letter: "
                    + Convert.ToHexString(rebuilt) + " against " + Convert.ToHexString(whole));
            }

            return parameters;
        }

        /// <summary>
        /// Sends the letter, then shows what arrives until the time is up.
        /// </summary>
        /// <param name="wait">
        /// How long to wait for answers.
        /// </param>
        /// <param name="cancel">
        /// Stops waiting.
        /// </param>
        /// <returns>
        /// True when the node sent the letter and at least one answer arrived.
        /// </returns>
        public bool Run(TimeSpan wait, CancellationToken cancel)
        {
            XmsgPortNumber port;
            XmsgStatus opened = _kernel.OpenPort(out port);
            if (opened.IsError)
            {
                Say("the node would not open a port: XMSG status " + opened.Explain());
                return false;
            }

            try
            {
                XmsgMagicNumber me;
                _kernel.ConvertPortToMagic(port, out me);
                Say("APPEND-REMOTE-BATCH to " + Machine + "(" + User + "): input " + InputFile + ", output " + OutputFile);
                XroutError sent = _letters(XftraRequests.ServerName, _machine, Serial, me, _parameters, ReadOnlySpan<byte>.Empty);
                if (sent != XroutError.XRSOK)
                {
                    Say("*** the node refused the letter: " + sent + " (" + (int)sent + ")");
                    return false;
                }

                Say("sent. Everything the machine says back is shown; a NAMED refusal is a good result, silence is the bad one.");
                // Until the time is up, or two seconds after the last answer: one letter may get more than one answer,
                // and how many is not known.
                Stopwatch waited = Stopwatch.StartNew();
                Stopwatch sinceAnswer = new Stopwatch();
                while (waited.Elapsed < wait && !cancel.IsCancellationRequested
                    && (Answers == 0 || sinceAnswer.Elapsed < TimeSpan.FromSeconds(2)))
                {
                    XmsgReceiveResult arrived = _kernel.Receive(port, XmsgWaitOptions.None);
                    if (!arrived.Received)
                    {
                        Thread.Sleep(20);
                        continue;
                    }

                    XmsgMagicNumber from = _kernel.GetMessageStatus(arrived.Message).Sender;
                    byte[] body = new byte[arrived.Length ?? 0];
                    int read = 0;
                    if (body.Length > 0)
                    {
                        _kernel.Read(arrived.Message, body, 0, out read);
                    }

                    _kernel.ReleaseBuffer(arrived.Message);
                    Array.Resize(ref body, read);
                    if (Answers == 0)
                    {
                        FirstAnswer = body;
                    }

                    Answers++;
                    sinceAnswer.Restart();
                    Say("<- " + arrived.MessageType + " from " + from + ", " + body.Length + " byte(s): " + Convert.ToHexString(body));
                }

                if (Answers == 0)
                {
                    Say("*** no answer in " + wait.TotalSeconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " s");
                }

                return Answers > 0;
            }
            finally
            {
                _kernel.ClosePort(port);
            }
        }

        private void Say(string line)
        {
            Log?.Invoke("[batch] " + line);
        }
    }
}
