//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Runs a program that checks our disks, such as c1541, xdftool or Toolshed, and never waits for it without end.
    /// </summary>
    /// <remarks>
    /// Every test that starts a program does it here. Both outputs are read in the background. Read one after the other, a program
    /// that fills the second one waits for the test while the test waits for the program; and read before the wait, a program that
    /// hangs is never stopped, because the wait with the time limit is not reached (Toolshed "os9 dir" hangs on a disk whose
    /// sector 0 is all FFh).
    /// </remarks>
    internal static class OutsideProgram
    {
        /// <summary>
        /// How long a program may take, in milliseconds. They all finish in a few seconds; the rest is for a busy computer.
        /// </summary>
        public const int DefaultLimit = 120000;

        /// <summary>
        /// What a program did.
        /// </summary>
        /// <param name="ExitCode">
        /// Its exit code.
        /// </param>
        /// <param name="Output">
        /// What it wrote to standard output.
        /// </param>
        /// <param name="Error">
        /// What it wrote to standard error.
        /// </param>
        public sealed record Result(int ExitCode, string Output, string Error);

        /// <summary>
        /// Runs a program with arguments.
        /// </summary>
        /// <param name="program">
        /// The program.
        /// </param>
        /// <param name="folder">
        /// The folder it starts in; empty for the folder of the tests.
        /// </param>
        /// <param name="arguments">
        /// The arguments.
        /// </param>
        /// <returns>
        /// What it did.
        /// </returns>
        /// <exception cref="TimeoutException">
        /// Thrown when it did not finish in time.
        /// </exception>
        public static Result Run(string program, string folder, params string[] arguments)
        {
            ProcessStartInfo start = new ProcessStartInfo(program) { WorkingDirectory = folder };
            for (int i = 0; i < arguments.Length; i++)
            {
                start.ArgumentList.Add(arguments[i]);
            }

            return Run(start);
        }

        /// <summary>
        /// Gives the path of a program that is named in a variable of the computer, or skips the test.
        /// </summary>
        /// <param name="variable">
        /// The variable, see eng/test-env.example.bat.
        /// </param>
        /// <returns>
        /// The program.
        /// </returns>
        public static string FromVariable(string variable)
        {
            string program = Environment.GetEnvironmentVariable(variable) ?? string.Empty;
            if (!File.Exists(program))
            {
                Assert.Ignore("Set " + variable + " to the program to run this test, see eng/test-env.example.bat");
            }

            return program;
        }

        /// <summary>
        /// Runs c1541 of VICE with commands typed one after the other.
        /// </summary>
        /// <param name="c1541">
        /// The program.
        /// </param>
        /// <param name="folder">
        /// The folder it starts in.
        /// </param>
        /// <param name="commands">
        /// The commands, without the last one, quit.
        /// </param>
        /// <returns>
        /// What it wrote to standard output.
        /// </returns>
        /// <exception cref="TimeoutException">
        /// Thrown when it did not finish in time.
        /// </exception>
        public static string RunC1541(string c1541, string folder, params string[] commands)
        {
            return Run(new ProcessStartInfo(c1541) { WorkingDirectory = folder }, DefaultLimit, string.Join('\n', commands) + "\nquit\n").Output;
        }

        /// <summary>
        /// Runs a program.
        /// </summary>
        /// <param name="start">
        /// The program and its arguments.
        /// </param>
        /// <param name="limit">
        /// How long it may take, in milliseconds.
        /// </param>
        /// <param name="input">
        /// What is typed into it, or null to leave its input alone.
        /// </param>
        /// <returns>
        /// What it did.
        /// </returns>
        /// <exception cref="TimeoutException">
        /// Thrown when it did not finish in time. It is stopped then, and the message says which program and arguments.
        /// </exception>
        /// <exception cref="System.ComponentModel.Win32Exception">
        /// Thrown when the program cannot be started, for example because it is not on this computer.
        /// </exception>
        public static Result Run(ProcessStartInfo start, int limit = DefaultLimit, string? input = null)
        {
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            start.RedirectStandardInput = input != null;
            long begin = Environment.TickCount64;
            using Process process = Process.Start(start)!;
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            if (input != null)
            {
                process.StandardInput.Write(input);
                process.StandardInput.Close();
            }

            // A program that ended can leave another one behind that keeps the outputs open, so reading them has the limit too.
            bool ended = process.WaitForExit(limit);
            int left = (int)Math.Max(0, limit - (Environment.TickCount64 - begin));
            if (!ended || !Task.WaitAll(new Task[] { output, error }, left))
            {
                // The test's own child, stopped by its handle and never by name.
                process.Kill(true);
                string arguments = start.ArgumentList.Count > 0 ? string.Join(' ', start.ArgumentList) : start.Arguments;
                Task.WaitAll(new Task[] { output, error }, 1000);
                string said = (output.IsCompletedSuccessfully ? output.Result : string.Empty) + (error.IsCompletedSuccessfully ? error.Result : string.Empty);
                throw new TimeoutException($"{start.FileName} {arguments} did not finish in {limit / 1000} seconds. It wrote:\n{said}");
            }

            return new Result(process.ExitCode, output.Result, error.Result);
        }
    }
}
