//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Diagnostics;
using NUnit.Framework;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// A program that a test starts can never stop the whole test run.
    /// </summary>
    [TestFixture]
    public sealed class OutsideProgramTests
    {
        private static readonly bool Windows = OperatingSystem.IsWindows();

        [Test]
        [CancelAfter(30000)]
        public void ProgramThatHangs_IsStopped_AndNamed()
        {
            ProcessStartInfo start = Shell(Windows ? "echo begin & ping -n 60 127.0.0.1" : "echo begin; sleep 60");
            long begin = Environment.TickCount64;
            TimeoutException error = Assert.Throws<TimeoutException>(() => OutsideProgram.Run(start, 1000))!;
            Assert.That(Environment.TickCount64 - begin, Is.LessThan(20000));
            Assert.That(error.Message, Does.Contain("echo begin").And.Contain("1 seconds"));
        }

        // More than a pipe holds (64 KB on Linux), to the output that a test is tempted to read last.
        [Test]
        public void ProgramThatWritesMuchToBothOutputs_Ends()
        {
            ProcessStartInfo start = Shell(Windows
                ? "(for /L %i in (1,1,3000) do @echo 0123456789012345678901234567890123456789012345678901234567890123456789 1>&2) & echo done"
                : "head -c 200000 /dev/zero | tr '\\0' x >&2; echo done");
            OutsideProgram.Result result = OutsideProgram.Run(start, 60000);
            Assert.That(result.ExitCode, Is.Zero);
            Assert.That(result.Output.Trim(), Is.EqualTo("done"));
            Assert.That(result.Error, Has.Length.GreaterThanOrEqualTo(200000));
        }

        [Test]
        public void Input_ExitCode_AndOutput_ArePassedOn()
        {
            OutsideProgram.Result result = OutsideProgram.Run(Shell(Windows ? "findstr b & exit 3" : "grep b; exit 3"), 60000, "abc\nxyz\n");
            Assert.That(result.Output.Trim(), Is.EqualTo("abc"));
            Assert.That(result.ExitCode, Is.EqualTo(3));
        }

        private static ProcessStartInfo Shell(string command)
        {
            // cmd takes the line as it is; quoting one argument, as ArgumentList does, would change it.
            return Windows ? new ProcessStartInfo("cmd.exe", "/d /c " + command) : new ProcessStartInfo("sh") { ArgumentList = { "-c", command } };
        }
    }
}
