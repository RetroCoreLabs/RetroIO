//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Protocols.Tnfs.Server.Handlers;

namespace RetroIO.Tests.TNFS;

/// <summary>
/// OPENDIRX, READDIRX, TELLDIR and SEEKDIR, checked against what the reference daemon tnfsd does
/// (src/directory.c: tnfs_opendirx, tnfs_readdirx,
/// tnfs_telldir, tnfs_seekdir; src/directory.h for the option bits; src/fileinfo.c for hidden entries).
/// </summary>
[TestFixture]
[Category("TNFS")]
public class TnfsDirectoryExtendedTests
{
    private const string Dir = "/tmp/tnfs/d";

    private MockFileSystemBackend _mockFS = null!;
    private SessionManager _sessionManager = null!;
    private DirectoryCommandHandler _dirs = null!;
    private TnfsSession _session = null!;

    [SetUp]
    public void Setup()
    {
        _mockFS = new MockFileSystemBackend();
        _mockFS.AddDirectory("/tmp/tnfs");
        _mockFS.AddDirectory(Dir);
        _sessionManager = new SessionManager(NullLogger<SessionManager>.Instance);
        _dirs = new DirectoryCommandHandler(_sessionManager, NullLogger<DirectoryCommandHandler>.Instance, _mockFS);
        _session = _sessionManager.CreateSession(IPAddress.Loopback, "/tmp/tnfs");
    }

    [TearDown]
    public void TearDown()
    {
        _sessionManager.Dispose();
    }

    // ---- constants --------------------------------------------------------------------------------------------

    /// <summary>
    /// The option bits are the ones in tnfsd src/directory.h.
    /// </summary>
    [Test]
    public void OptionConstants_MatchDirectoryH()
    {
        Assert.That(TnfsConstants.TNFS_DIROPT_NO_FOLDERSFIRST, Is.EqualTo(0x01));
        Assert.That(TnfsConstants.TNFS_DIROPT_NO_SKIPHIDDEN, Is.EqualTo(0x02));
        Assert.That(TnfsConstants.TNFS_DIROPT_NO_SKIPSPECIAL, Is.EqualTo(0x04));
        Assert.That(TnfsConstants.TNFS_DIROPT_DIR_PATTERN, Is.EqualTo(0x08));
        Assert.That(TnfsConstants.TNFS_DIROPT_TRAVERSE, Is.EqualTo(0x10));
        Assert.That(TnfsConstants.TNFS_DIROPT_NO_FOLDERS, Is.EqualTo(0x20));
        Assert.That(TnfsConstants.TNFS_DIRSORT_NONE, Is.EqualTo(0x01));
        Assert.That(TnfsConstants.TNFS_DIRSORT_CASE, Is.EqualTo(0x02));
        Assert.That(TnfsConstants.TNFS_DIRSORT_DESCENDING, Is.EqualTo(0x04));
        Assert.That(TnfsConstants.TNFS_DIRSORT_MODIFIED, Is.EqualTo(0x08));
        Assert.That(TnfsConstants.TNFS_DIRSORT_SIZE, Is.EqualTo(0x10));
        Assert.That(TnfsConstants.TNFS_DIRSTATUS_EOF, Is.EqualTo(0x01));
    }

    // ---- OPENDIRX ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The OPENDIRX answer is the handle and the number of entries, 2 bytes little-endian.
    /// </summary>
    [Test]
    public void OpenDirX_Reply_IsHandleAndEntryCount()
    {
        AddFiles("a", "b", "c");
        _mockFS.AddDirectory(Dir + "/sub");

        TnfsMessage open = _dirs.HandleOpenDirX(OpenDirX(0, 0, 0, "", "/d"));

        Assert.That((TnfsReturnCode)open.Header.Status, Is.EqualTo(TnfsReturnCode.SUCCESS));
        Assert.That(open.Data.Length, Is.EqualTo(3));
        Assert.That(open.Data.Span[1] | (open.Data.Span[2] << 8), Is.EqualTo(4));
    }

    /// <summary>
    /// A request whose pattern string runs to the end (no second string) has no pattern: that string is the path.
    /// </summary>
    [Test]
    public void OpenDirX_OneStringOnly_IsThePath()
    {
        AddFiles("a");
        byte[] body = { 0, 0, 0, 0, (byte)'/', (byte)'d', 0 };

        TnfsMessage open = _dirs.HandleOpenDirX(Build(TnfsConstants.TNFS_OPENDIRX, body));

        Assert.That((TnfsReturnCode)open.Header.Status, Is.EqualTo(TnfsReturnCode.SUCCESS));
        Assert.That(ReadAllNames(open.Data.Span[0]), Is.EqualTo(new[] { "a" }));
    }

    /// <summary>
    /// Fewer than 7 bytes, or a last byte that is not 0, is EINVAL.
    /// </summary>
    [Test]
    public void OpenDirX_ShortOrUnterminated_IsEinval()
    {
        TnfsMessage shortOne = _dirs.HandleOpenDirX(Build(TnfsConstants.TNFS_OPENDIRX, new byte[] { 0, 0, 0, 0, 0, 0 }));
        TnfsMessage open = _dirs.HandleOpenDirX(Build(TnfsConstants.TNFS_OPENDIRX, new byte[] { 0, 0, 0, 0, 0, (byte)'/', (byte)'d' }));

        Assert.That((TnfsReturnCode)shortOne.Header.Status, Is.EqualTo(TnfsReturnCode.EINVAL));
        Assert.That((TnfsReturnCode)open.Header.Status, Is.EqualTo(TnfsReturnCode.EINVAL));
    }

    /// <summary>
    /// A folder that is not there is ENOENT.
    /// </summary>
    [Test]
    public void OpenDirX_MissingFolder_IsEnoent()
    {
        TnfsMessage open = _dirs.HandleOpenDirX(OpenDirX(0, 0, 0, "", "/nothere"));

        Assert.That((TnfsReturnCode)open.Header.Status, Is.EqualTo(TnfsReturnCode.ENOENT));
    }

    /// <summary>
    /// The pattern uses * and ?, with letters matched in either case, and applies to files only.
    /// </summary>
    [Test]
    public void OpenDirX_Pattern_MatchesFilesCaseInsensitive_AndLeavesFoldersAlone()
    {
        AddFiles("A.TXT", "x.txt", "y.bin", "ab.txt");
        _mockFS.AddDirectory(Dir + "/sub");

        Assert.That(ListNames(0, 0, "*.txt"), Is.EqualTo(new[] { "sub", "A.TXT", "ab.txt", "x.txt" }));
        Assert.That(ListNames(0, 0, "?.txt"), Is.EqualTo(new[] { "sub", "A.TXT", "x.txt" }));
    }

    /// <summary>
    /// With DIR_PATTERN the pattern applies to folders as well.
    /// </summary>
    [Test]
    public void OpenDirX_DirPattern_AppliesThePatternToFolders()
    {
        AddFiles("x.txt");
        _mockFS.AddDirectory(Dir + "/sub");
        _mockFS.AddDirectory(Dir + "/s.txt");

        Assert.That(ListNames(TnfsConstants.TNFS_DIROPT_DIR_PATTERN, 0, "*.txt"), Is.EqualTo(new[] { "s.txt", "x.txt" }));
    }

    /// <summary>
    /// Folders come first, each list sorted on its own; NO_FOLDERSFIRST sorts them in with the files.
    /// </summary>
    [Test]
    public void OpenDirX_FoldersFirst_UnlessNoFoldersFirst()
    {
        AddFiles("a", "c");
        _mockFS.AddDirectory(Dir + "/b");
        _mockFS.AddDirectory(Dir + "/z");

        Assert.That(ListNames(0, 0, ""), Is.EqualTo(new[] { "b", "z", "a", "c" }));
        Assert.That(ListNames(TnfsConstants.TNFS_DIROPT_NO_FOLDERSFIRST, 0, ""), Is.EqualTo(new[] { "a", "b", "c", "z" }));
    }

    /// <summary>
    /// NO_FOLDERS leaves folders out.
    /// </summary>
    [Test]
    public void OpenDirX_NoFolders_LeavesFoldersOut()
    {
        AddFiles("a");
        _mockFS.AddDirectory(Dir + "/b");

        Assert.That(ListNames(TnfsConstants.TNFS_DIROPT_NO_FOLDERS, 0, ""), Is.EqualTo(new[] { "a" }));
    }

    /// <summary>
    /// A name starting with a dot is hidden (tnfsd fileinfo.c, the POSIX build) and left out, unless NO_SKIPHIDDEN;
    /// then it is listed with the hidden flag 0x02.
    /// </summary>
    [Test]
    public void OpenDirX_HiddenEntries_SkippedUnlessNoSkipHidden()
    {
        AddFiles("a", ".hid");

        Assert.That(ListNames(0, 0, ""), Is.EqualTo(new[] { "a" }));

        List<Entry> all = ListEntries(TnfsConstants.TNFS_DIROPT_NO_SKIPHIDDEN, 0, "");
        Assert.That(all.Count, Is.EqualTo(2));
        Assert.That(all[0].Name, Is.EqualTo(".hid"));
        Assert.That(all[0].Flags, Is.EqualTo(TnfsConstants.TNFS_DIRENTRY_HIDDEN));
        Assert.That(all[1].Flags, Is.EqualTo(0));
    }

    /// <summary>
    /// Default sort is by name without regard to case; CASE makes it case-sensitive (byte order); DESCENDING reverses.
    /// </summary>
    [Test]
    public void OpenDirX_SortByName_CaseAndDescending()
    {
        AddFiles("b", "A", "C", "a_");

        Assert.That(ListNames(0, 0, ""), Is.EqualTo(new[] { "A", "a_", "b", "C" }));
        Assert.That(ListNames(0, TnfsConstants.TNFS_DIRSORT_CASE, ""), Is.EqualTo(new[] { "A", "C", "a_", "b" }));
        Assert.That(ListNames(0, TnfsConstants.TNFS_DIRSORT_DESCENDING, ""), Is.EqualTo(new[] { "C", "b", "a_", "A" }));
    }

    /// <summary>
    /// SIZE sorts on the size, smallest first.
    /// </summary>
    [Test]
    public void OpenDirX_SortBySize()
    {
        _mockFS.AddFile(Dir + "/big", new byte[300]);
        _mockFS.AddFile(Dir + "/small", new byte[1]);
        _mockFS.AddFile(Dir + "/mid", new byte[20]);

        Assert.That(ListNames(0, TnfsConstants.TNFS_DIRSORT_SIZE, ""), Is.EqualTo(new[] { "small", "mid", "big" }));
        Assert.That(ListNames(0, (byte)(TnfsConstants.TNFS_DIRSORT_SIZE | TnfsConstants.TNFS_DIRSORT_DESCENDING), ""),
            Is.EqualTo(new[] { "big", "mid", "small" }));
    }

    /// <summary>
    /// MODIFIED sorts on the last write time, oldest first.
    /// </summary>
    [Test]
    public void OpenDirX_SortByModified()
    {
        AddFiles("new", "old", "mid");
        _mockFS.WriteTimes[Dir + "/new"] = new DateTime(2020, 1, 3, 0, 0, 0, DateTimeKind.Utc);
        _mockFS.WriteTimes[Dir + "/old"] = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _mockFS.WriteTimes[Dir + "/mid"] = new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc);

        Assert.That(ListNames(0, TnfsConstants.TNFS_DIRSORT_MODIFIED, ""), Is.EqualTo(new[] { "old", "mid", "new" }));
    }

    /// <summary>
    /// Times more than 2^31 seconds apart still sort oldest first.
    /// </summary>
    [Test]
    public void OpenDirX_SortByModified_TimesFarApart()
    {
        AddFiles("late", "early");
        _mockFS.WriteTimes[Dir + "/late"] = new DateTime(2050, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _mockFS.WriteTimes[Dir + "/early"] = new DateTime(1971, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.That(ListNames(0, TnfsConstants.TNFS_DIRSORT_MODIFIED, ""), Is.EqualTo(new[] { "early", "late" }));
    }

    /// <summary>
    /// NONE gives the reverse of the order the folder gave the entries in, as tnfsd does.
    /// </summary>
    [Test]
    public void OpenDirX_SortNone_IsTheReverseOfTheFolderOrder()
    {
        AddFiles("m", "a", "z");

        Assert.That(ListNames(0, TnfsConstants.TNFS_DIRSORT_NONE, ""), Is.EqualTo(new[] { "z", "a", "m" }));
    }

    /// <summary>
    /// Entries with equal keys stay in the order the folder gave them, also with DESCENDING.
    /// </summary>
    [Test]
    public void OpenDirX_EqualKeys_ComeInTheFolderOrder()
    {
        AddFiles("e1", "e2", "e3", "e4", "e5");

        Assert.That(ListNames(0, TnfsConstants.TNFS_DIRSORT_SIZE, ""), Is.EqualTo(new[] { "e1", "e2", "e3", "e4", "e5" }));
        Assert.That(ListNames(0, (byte)(TnfsConstants.TNFS_DIRSORT_SIZE | TnfsConstants.TNFS_DIRSORT_DESCENDING), ""),
            Is.EqualTo(new[] { "e1", "e2", "e3", "e4", "e5" }));
    }

    /// <summary>
    /// maxresults stops the list after that many entries, counted in folder order before sorting.
    /// </summary>
    [Test]
    public void OpenDirX_MaxResults_StopsTheList()
    {
        AddFiles("d", "c", "b", "a");

        TnfsMessage open = _dirs.HandleOpenDirX(OpenDirX(0, 0, 2, "", "/d"));

        Assert.That(open.Data.Span[1] | (open.Data.Span[2] << 8), Is.EqualTo(2));
        Assert.That(ReadAllNames(open.Data.Span[0]), Is.EqualTo(new[] { "c", "d" }));
    }

    /// <summary>
    /// Only entries that are kept count towards maxresults.
    /// </summary>
    [Test]
    public void OpenDirX_MaxResults_CountsOnlyKeptEntries()
    {
        AddFiles("a.dat", ".h.txt", "b.txt", "c.dat", "d.txt", "e.txt");

        TnfsMessage open = _dirs.HandleOpenDirX(OpenDirX(0, 0, 2, "*.txt", "/d"));

        Assert.That(ReadAllNames(open.Data.Span[0]), Is.EqualTo(new[] { "b.txt", "d.txt" }));
    }

    /// <summary>
    /// Patterns with several stars, stars that take nothing, and a pattern that must reach the end of the name.
    /// </summary>
    /// <param name="pattern">
    /// The pattern.
    /// </param>
    /// <param name="expected">
    /// The names that match, separated by spaces.
    /// </param>
    [TestCase("*a*b", "aab ab abab")]
    [TestCase("ab*", "ab aba abab abc")]
    [TestCase("**b**c**", "abc")]
    [TestCase("a??", "aab aba abc")]
    [TestCase("ab", "ab")]
    [TestCase("*x", "")]
    public void OpenDirX_PatternWithStars(string pattern, string expected)
    {
        AddFiles("ab", "aab", "aba", "abab", "abc");

        Assert.That(string.Join(" ", ListNames(0, 0, pattern)), Is.EqualTo(expected));
    }

    /// <summary>
    /// TRAVERSE (a listing of all sub-folders) is not done here, so it is refused with ENOSYS instead of listing one level.
    /// </summary>
    [Test]
    public void OpenDirX_Traverse_IsRefused()
    {
        AddFiles("a");

        TnfsMessage open = _dirs.HandleOpenDirX(OpenDirX(TnfsConstants.TNFS_DIROPT_TRAVERSE, 0, 0, "", "/d"));

        Assert.That((TnfsReturnCode)open.Header.Status, Is.EqualTo(TnfsReturnCode.ENOSYS));
        Assert.That(open.Data.Length, Is.EqualTo(0));
    }

    /// <summary>
    /// A .ignore file in the folder leaves out the names its patterns match; blank lines and # lines are not patterns.
    /// </summary>
    [Test]
    public void OpenDirX_IgnoreFile_LeavesOutMatchingNames()
    {
        AddFiles("keep.txt", "old.BAK", "secret1", "b.dat", "c.dat");
        _mockFS.AddFile(Dir + "/.ignore", Encoding.ASCII.GetBytes("  *.bak\r\n# secret is not a pattern here\n\nsecret*\n[ab].dat\n"));

        Assert.That(ListNames(0, 0, ""), Is.EqualTo(new[] { "c.dat", "keep.txt" }));
    }

    /// <summary>
    /// The .ignore pattern rules of tnfsd src/match.c with its src/match.h settings: either case, a leading dot
    /// matched by *, sets and ranges, \ for a literal, ** at the end, **/ for any folders, and ** before anything
    /// else matching nothing; a pattern ending in / matches no plain name.
    /// </summary>
    [Test]
    public void IgnoreGlob_FollowsTnfsdRules()
    {
        Assert.That(TnfsIgnoreGlob.IsMatch("Old.BAK", "*.bak"), Is.True);
        Assert.That(TnfsIgnoreGlob.IsMatch(".hidden", "*"), Is.True);
        Assert.That(TnfsIgnoreGlob.IsMatch("bx", "[a-c]x"), Is.True);
        Assert.That(TnfsIgnoreGlob.IsMatch("dx", "[a-c]x"), Is.False);
        Assert.That(TnfsIgnoreGlob.IsMatch("dx", "[!a-c]x"), Is.True);
        Assert.That(TnfsIgnoreGlob.IsMatch("a*", "a\\*"), Is.True);
        Assert.That(TnfsIgnoreGlob.IsMatch("ab", "a\\*"), Is.False);
        Assert.That(TnfsIgnoreGlob.IsMatch("anything", "**"), Is.True);
        Assert.That(TnfsIgnoreGlob.IsMatch("foo", "**/foo"), Is.True);
        Assert.That(TnfsIgnoreGlob.IsMatch("foo", "/foo"), Is.True);
        Assert.That(TnfsIgnoreGlob.IsMatch("axb", "a**b"), Is.False);
        Assert.That(TnfsIgnoreGlob.IsMatch("build", "build/"), Is.False);
        Assert.That(TnfsIgnoreGlob.IsMatch("abc", "a?c"), Is.True);
        Assert.That(TnfsIgnoreGlob.IsMatch("abcd", "a?c"), Is.False);
    }

    // ---- READDIRX ---------------------------------------------------------------------------------------------

    /// <summary>
    /// One READDIRX packs several entries behind a 4-byte header: count, status (EOF bit set when the list is used
    /// up), and the position of the first entry. The next call answers EOF.
    /// </summary>
    [Test]
    public void ReadDirX_PacksSeveralEntries_SetsEofBit_ThenAnswersEof()
    {
        _mockFS.AddFile(Dir + "/b", new byte[0x0102]);
        AddFiles("a", "c");
        _mockFS.WriteTimes[Dir + "/b"] = DateTimeOffset.FromUnixTimeSeconds(0x01020304).UtcDateTime;
        byte handle = Open(0, 0, "");

        TnfsMessage read = _dirs.HandleReadDirX(Build(TnfsConstants.TNFS_READDIRX, new byte[] { handle, 0 }));

        Assert.That((TnfsReturnCode)read.Header.Status, Is.EqualTo(TnfsReturnCode.SUCCESS));
        ReadOnlySpan<byte> d = read.Data.Span;
        Assert.That(d[0], Is.EqualTo(3), "count");
        Assert.That(d[1], Is.EqualTo(TnfsConstants.TNFS_DIRSTATUS_EOF), "status");
        Assert.That(d[2] | (d[3] << 8), Is.EqualTo(0), "dirpos");
        Assert.That(d.Length, Is.EqualTo(4 + 3 * (14 + 1)));
        // Second entry is "b": flags, size, mtime, ctime, name, 0.
        int at = 4 + 15;
        Assert.That(d[at], Is.EqualTo(0));
        Assert.That(BitConverter.ToUInt32(d.Slice(at + 1, 4)), Is.EqualTo(0x0102u));
        Assert.That(BitConverter.ToUInt32(d.Slice(at + 5, 4)), Is.EqualTo(0x01020304u));
        Assert.That(d[at + 13], Is.EqualTo((byte)'b'));
        Assert.That(d[at + 14], Is.EqualTo(0));

        TnfsMessage end = _dirs.HandleReadDirX(Build(TnfsConstants.TNFS_READDIRX, new byte[] { handle, 0 }));
        Assert.That((TnfsReturnCode)end.Header.Status, Is.EqualTo(TnfsReturnCode.EOF));
        Assert.That(end.Data.Length, Is.EqualTo(0));
    }

    /// <summary>
    /// An entry that would take the data past 527 bytes (TNFS_MAX_PAYLOAD) waits for the next reply, whose dirpos
    /// says where it starts.
    /// </summary>
    [Test]
    public void ReadDirX_StopsBefore527Bytes_AndCarriesTheRest()
    {
        for (int i = 0; i < 6; i++)
        {
            _mockFS.AddFile(Dir + "/" + (char)('a' + i) + new string('x', 99), new byte[1]);
        }
        byte handle = Open(0, 0, "");

        TnfsMessage first = _dirs.HandleReadDirX(Build(TnfsConstants.TNFS_READDIRX, new byte[] { handle, 0 }));
        TnfsMessage second = _dirs.HandleReadDirX(Build(TnfsConstants.TNFS_READDIRX, new byte[] { handle, 0 }));

        // 4 + 4 * 114 = 460; a fifth entry would make 574.
        Assert.That(first.Data.Span[0], Is.EqualTo(4));
        Assert.That(first.Data.Span[1], Is.EqualTo(0), "not at the end yet");
        Assert.That(first.Data.Length, Is.EqualTo(460));
        Assert.That(second.Data.Span[0], Is.EqualTo(2));
        Assert.That(second.Data.Span[1], Is.EqualTo(TnfsConstants.TNFS_DIRSTATUS_EOF));
        Assert.That(second.Data.Span[2] | (second.Data.Span[3] << 8), Is.EqualTo(4), "dirpos");
        Assert.That(second.Data.Span[4 + 13], Is.EqualTo((byte)'e'));
    }

    /// <summary>
    /// A count above 0 limits the entries in one reply.
    /// </summary>
    [Test]
    public void ReadDirX_Count_LimitsTheReply()
    {
        AddFiles("a", "b", "c");
        byte handle = Open(0, 0, "");

        TnfsMessage first = _dirs.HandleReadDirX(Build(TnfsConstants.TNFS_READDIRX, new byte[] { handle, 2 }));
        TnfsMessage second = _dirs.HandleReadDirX(Build(TnfsConstants.TNFS_READDIRX, new byte[] { handle, 2 }));

        Assert.That(first.Data.Span[0], Is.EqualTo(2));
        Assert.That(first.Data.Span[1], Is.EqualTo(0));
        Assert.That(second.Data.Span[0], Is.EqualTo(1));
        Assert.That(second.Data.Span[1], Is.EqualTo(TnfsConstants.TNFS_DIRSTATUS_EOF));
        Assert.That(second.Data.Span[2] | (second.Data.Span[3] << 8), Is.EqualTo(2));
    }

    /// <summary>
    /// READDIRX with data that is not exactly 2 bytes, or a handle number out of range, is EBADF.
    /// </summary>
    [Test]
    public void ReadDirX_BadLengthOrHandle_IsEbadf()
    {
        AddFiles("a");
        byte handle = Open(0, 0, "");

        TnfsMessage oneByte = _dirs.HandleReadDirX(Build(TnfsConstants.TNFS_READDIRX, new byte[] { handle }));
        TnfsMessage outOfRange = _dirs.HandleReadDirX(Build(TnfsConstants.TNFS_READDIRX, new byte[] { 200, 0 }));

        Assert.That((TnfsReturnCode)oneByte.Header.Status, Is.EqualTo(TnfsReturnCode.EBADF));
        Assert.That((TnfsReturnCode)outOfRange.Header.Status, Is.EqualTo(TnfsReturnCode.EBADF));
    }

    /// <summary>
    /// A handle opened with plain OPENDIR has no list for READDIRX, so READDIRX answers EOF, as in tnfsd.
    /// </summary>
    [Test]
    public void ReadDirX_OnPlainOpenDirHandle_IsEof()
    {
        AddFiles("a");
        TnfsMessage open = _dirs.HandleOpenDir(Build(TnfsConstants.TNFS_OPENDIR, new byte[] { (byte)'/', (byte)'d', 0 }));

        TnfsMessage read = _dirs.HandleReadDirX(Build(TnfsConstants.TNFS_READDIRX, new byte[] { open.Data.Span[0], 0 }));

        Assert.That((TnfsReturnCode)read.Header.Status, Is.EqualTo(TnfsReturnCode.EOF));
    }

    /// <summary>
    /// READDIR on an OPENDIRX handle walks the same sorted, filtered list.
    /// </summary>
    [Test]
    public void ReadDir_OnOpenDirXHandle_WalksTheSameList()
    {
        AddFiles("b", "a", ".h");
        _mockFS.AddDirectory(Dir + "/z");
        byte handle = Open(0, 0, "");

        List<string> names = new List<string>();
        for (int i = 0; i < 10; i++)
        {
            TnfsMessage read = _dirs.HandleReadDir(Build(TnfsConstants.TNFS_READDIR, new byte[] { handle }));
            if ((TnfsReturnCode)read.Header.Status == TnfsReturnCode.EOF)
            {
                break;
            }
            names.Add(Encoding.ASCII.GetString(read.Data.Span.Slice(0, read.Data.Length - 1)));
        }

        Assert.That(names, Is.EqualTo(new[] { "z", "a", "b" }));
    }

    // ---- TELLDIR / SEEKDIR ------------------------------------------------------------------------------------

    /// <summary>
    /// TELLDIR gives the index of the next entry; SEEKDIR moves to an index; past the end is at the end.
    /// </summary>
    [Test]
    public void TellDir_SeekDir_RoundTrip()
    {
        AddFiles("a", "b", "c");
        byte handle = Open(0, 0, "");
        _dirs.HandleReadDirX(Build(TnfsConstants.TNFS_READDIRX, new byte[] { handle, 2 }));

        TnfsMessage tell = _dirs.HandleTellDir(Build(TnfsConstants.TNFS_TELLDIR, new byte[] { handle }));
        Assert.That((TnfsReturnCode)tell.Header.Status, Is.EqualTo(TnfsReturnCode.SUCCESS));
        Assert.That(tell.Data.Length, Is.EqualTo(4));
        Assert.That(BitConverter.ToUInt32(tell.Data.Span), Is.EqualTo(2u));

        TnfsMessage seek = _dirs.HandleSeekDir(Build(TnfsConstants.TNFS_SEEKDIR, new byte[] { handle, 1, 0, 0, 0 }));
        Assert.That((TnfsReturnCode)seek.Header.Status, Is.EqualTo(TnfsReturnCode.SUCCESS));
        Assert.That(seek.Data.Length, Is.EqualTo(0));
        TnfsMessage read = _dirs.HandleReadDirX(Build(TnfsConstants.TNFS_READDIRX, new byte[] { handle, 1 }));
        Assert.That(read.Data.Span[2] | (read.Data.Span[3] << 8), Is.EqualTo(1));
        Assert.That(read.Data.Span[4 + 13], Is.EqualTo((byte)'b'));

        _dirs.HandleSeekDir(Build(TnfsConstants.TNFS_SEEKDIR, new byte[] { handle, 99, 0, 0, 0 }));
        TnfsMessage past = _dirs.HandleReadDirX(Build(TnfsConstants.TNFS_READDIRX, new byte[] { handle, 0 }));
        Assert.That((TnfsReturnCode)past.Header.Status, Is.EqualTo(TnfsReturnCode.EOF));
        TnfsMessage tellEnd = _dirs.HandleTellDir(Build(TnfsConstants.TNFS_TELLDIR, new byte[] { handle }));
        Assert.That(BitConverter.ToUInt32(tellEnd.Data.Span), Is.EqualTo(3u), "at the end: the entry count");
    }

    /// <summary>
    /// TELLDIR and SEEKDIR with the wrong length or a handle that is not open are EBADF.
    /// </summary>
    [Test]
    public void TellDir_SeekDir_BadLengthOrClosedHandle_IsEbadf()
    {
        AddFiles("a");
        byte handle = Open(0, 0, "");

        Assert.That(Status(_dirs.HandleTellDir(Build(TnfsConstants.TNFS_TELLDIR, new byte[] { handle, 0 }))), Is.EqualTo(TnfsReturnCode.EBADF));
        Assert.That(Status(_dirs.HandleTellDir(Build(TnfsConstants.TNFS_TELLDIR, new byte[] { 5 }))), Is.EqualTo(TnfsReturnCode.EBADF));
        Assert.That(Status(_dirs.HandleSeekDir(Build(TnfsConstants.TNFS_SEEKDIR, new byte[] { handle, 0, 0, 0 }))), Is.EqualTo(TnfsReturnCode.EBADF));
        Assert.That(Status(_dirs.HandleSeekDir(Build(TnfsConstants.TNFS_SEEKDIR, new byte[] { 5, 0, 0, 0, 0 }))), Is.EqualTo(TnfsReturnCode.EBADF));
    }

    // ---- helpers ----------------------------------------------------------------------------------------------

    private struct Entry
    {
        public byte Flags;
        public string Name;
    }

    private void AddFiles(params string[] names)
    {
        for (int i = 0; i < names.Length; i++)
        {
            _mockFS.AddFile(Dir + "/" + names[i], new byte[1]);
        }
    }

    private static TnfsReturnCode Status(TnfsMessage message)
    {
        return (TnfsReturnCode)message.Header.Status;
    }

    private byte Open(byte dirOptions, byte sortOptions, string pattern)
    {
        TnfsMessage open = _dirs.HandleOpenDirX(OpenDirX(dirOptions, sortOptions, 0, pattern, "/d"));
        Assert.That((TnfsReturnCode)open.Header.Status, Is.EqualTo(TnfsReturnCode.SUCCESS), "opendirx");
        return open.Data.Span[0];
    }

    private List<string> ListNames(byte dirOptions, byte sortOptions, string pattern)
    {
        List<Entry> entries = ListEntries(dirOptions, sortOptions, pattern);
        List<string> names = new List<string>();
        for (int i = 0; i < entries.Count; i++)
        {
            names.Add(entries[i].Name);
        }
        return names;
    }

    private List<Entry> ListEntries(byte dirOptions, byte sortOptions, string pattern)
    {
        byte handle = Open(dirOptions, sortOptions, pattern);
        List<Entry> entries = ReadAll(handle);
        _dirs.HandleCloseDir(Build(TnfsConstants.TNFS_CLOSEDIR, new byte[] { handle }));
        return entries;
    }

    private List<string> ReadAllNames(byte handle)
    {
        List<Entry> entries = ReadAll(handle);
        List<string> names = new List<string>();
        for (int i = 0; i < entries.Count; i++)
        {
            names.Add(entries[i].Name);
        }
        return names;
    }

    private List<Entry> ReadAll(byte handle)
    {
        List<Entry> entries = new List<Entry>();
        for (int guard = 0; guard < 100; guard++)
        {
            TnfsMessage read = _dirs.HandleReadDirX(Build(TnfsConstants.TNFS_READDIRX, new byte[] { handle, 0 }));
            if ((TnfsReturnCode)read.Header.Status != TnfsReturnCode.SUCCESS)
            {
                Assert.That((TnfsReturnCode)read.Header.Status, Is.EqualTo(TnfsReturnCode.EOF), "readdirx");
                return entries;
            }

            ReadOnlySpan<byte> d = read.Data.Span;
            int count = d[0];
            int at = 4;
            for (int i = 0; i < count; i++)
            {
                int end = at + 13;
                while (d[end] != 0)
                {
                    end++;
                }
                entries.Add(new Entry { Flags = d[at], Name = Encoding.ASCII.GetString(d.Slice(at + 13, end - at - 13)) });
                at = end + 1;
            }

            if ((d[1] & TnfsConstants.TNFS_DIRSTATUS_EOF) != 0)
            {
                return entries;
            }
        }
        Assert.Fail("READDIRX never reached the end");
        return entries;
    }

    private TnfsMessage OpenDirX(byte dirOptions, byte sortOptions, ushort maxResults, string pattern, string path)
    {
        List<byte> body = new List<byte> { dirOptions, sortOptions, (byte)(maxResults & 0xFF), (byte)(maxResults >> 8) };
        body.AddRange(Encoding.ASCII.GetBytes(pattern));
        body.Add(0x00);
        body.AddRange(Encoding.ASCII.GetBytes(path));
        body.Add(0x00);
        return Build(TnfsConstants.TNFS_OPENDIRX, body.ToArray());
    }

    private TnfsMessage Build(byte command, byte[] body)
    {
        List<byte> packet = new List<byte>();
        packet.AddRange(BitConverter.GetBytes(_session.SessionId));
        packet.Add(0x00);
        packet.Add(command);
        packet.AddRange(body);
        return TnfsMessage.ParseRequest(packet.ToArray(), IPAddress.Loopback, 0);
    }
}
