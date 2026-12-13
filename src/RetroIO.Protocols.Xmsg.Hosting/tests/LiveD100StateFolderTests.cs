//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Globalization;
using System.IO;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// The live D100 tests share one state folder for the whole run, made under the temp folder and
    /// deleted at the end; a folder named by <c>RETROIO_D100_STATE_FOLDER</c> is used and kept.
    /// Needs no D100.
    /// </summary>
    public sealed class LiveD100StateFolderTests
    {
        [Fact]
        public void TheRunsFolder_IsTheSameEveryTime_AndExists()
        {
            string first = LiveD100StateFolder.ForThisRun;
            string second = LiveD100StateFolder.ForThisRun;

            Assert.Equal(first, second);
            Assert.True(Directory.Exists(first), first);
        }

        [Fact]
        public void WithNoKeptFolder_ANewOneIsMadeUnderTemp_NamedByTheProcess_AndDeletedAtTheEnd()
        {
            string path;
            using (LiveD100StateFolder folder = new LiveD100StateFolder(null))
            {
                path = folder.Path;
                Assert.True(folder.Made);
                Assert.True(Directory.Exists(path), path);
                Assert.StartsWith(Path.GetTempPath(), path, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "-", Path.GetFileName(path), StringComparison.Ordinal);
                File.WriteAllText(Path.Combine(path, "xmsg-session-port.state"), "0x0231");
            }

            Assert.False(Directory.Exists(path), path);
        }

        [Fact]
        public void AKeptFolder_IsUsed_AndNotDeleted()
        {
            using TempFolder kept = new TempFolder();
            using (LiveD100StateFolder folder = new LiveD100StateFolder(kept.Path))
            {
                Assert.Equal(kept.Path, folder.Path);
                Assert.False(folder.Made);
            }

            Assert.True(Directory.Exists(kept.Path), kept.Path);
        }
    }
}
