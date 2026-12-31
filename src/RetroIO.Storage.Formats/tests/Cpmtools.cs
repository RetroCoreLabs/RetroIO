//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using NUnit.Framework;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Runs cpmtools in WSL as an independent check on CP/M images in the CP/M tests.
    /// </summary>
    internal static class Cpmtools
    {
        // Runs a command line in WSL in the given Windows folder; the test is ignored when WSL or
        // cpmtools is not installed.
        public static string Run(string folder, string commands)
        {
            string wslFolder = "/mnt/" + char.ToLowerInvariant(folder[0]) + folder.Substring(2).Replace('\\', '/');
            System.Diagnostics.ProcessStartInfo start = new System.Diagnostics.ProcessStartInfo("wsl");
            start.ArgumentList.Add("-e");
            start.ArgumentList.Add("sh");
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("command -v cpmcp >/dev/null || exit 99; cd '" + wslFolder + "' && " + commands);
            OutsideProgram.Result result;
            try
            {
                result = OutsideProgram.Run(start);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                Assert.Ignore("WSL is not installed; this check needs cpmtools in WSL.");
                return string.Empty;
            }

            string output = result.Output + result.Error;
            if (result.ExitCode == 99)
            {
                Assert.Ignore("cpmtools is not installed in WSL (apt install cpmtools).");
            }

            Assert.That(result.ExitCode, Is.EqualTo(0), "cpmtools failed: " + output);
            return output;
        }
    }
}
