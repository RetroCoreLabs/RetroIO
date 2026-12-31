//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Diagnostics;
using System.IO;
using System.Threading;
using NUnit.Framework;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Opening a file that a test has just written. On Windows another program, such as a virus scanner, can hold it for a moment.
    /// </summary>
    [TestFixture]
    public sealed class NewFileTests
    {
        private const int Patience = 2000; // milliseconds
        private const int SharingViolation = 32;
        private const int LockViolation = 33;

        /// <summary>
        /// Opens a file for reading and writing, for this test alone. It tries again for two seconds while another program holds it.
        /// </summary>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <returns>
        /// The open file.
        /// </returns>
        internal static FileStream Open(string path)
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException held) when ((held.HResult & 0xFFFF) is SharingViolation or LockViolation && clock.ElapsedMilliseconds < Patience)
                {
                    Thread.Sleep(20);
                }
            }
        }

        [Test]
        [Platform("Win", Reason = "Other systems do not lock files")]
        public void AFileThatIsHeldForAMoment_IsOpened_AndOneThatStaysHeldGivesTheError()
        {
            string path = Path.GetTempFileName();
            try
            {
                FileStream other = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using (Timer letGo = new Timer(_ => other.Dispose(), null, 200, Timeout.Infinite))
                using (FileStream mine = Open(path))
                {
                    Assert.That(mine.CanWrite, Is.True);
                }

                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    Assert.That(Assert.Throws<IOException>(() => Open(path).Dispose())!.HResult & 0xFFFF, Is.EqualTo(SharingViolation));
                }
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
