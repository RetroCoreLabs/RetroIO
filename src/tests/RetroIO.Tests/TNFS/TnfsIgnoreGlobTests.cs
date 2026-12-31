//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using NUnit.Framework;
using RetroIO.Protocols.Tnfs.Server;

namespace RetroIO.Tests.TNFS;

/// <summary>
/// Tests the pattern rules of a <c>.ignore</c> file, <see cref="TnfsIgnoreGlob"/>.
/// </summary>
[TestFixture]
public class TnfsIgnoreGlobTests
{
    /// <summary>
    /// Each rule on its own: a text, a pattern and whether they match.
    /// </summary>
    // * and ? stop at a folder separator
    [TestCase("", "", true)]
    [TestCase("a", "", false)]
    [TestCase("abc", "abc", true)]
    [TestCase("abc", "ab", false)]
    [TestCase("ab", "abc", false)]
    [TestCase("abc", "*", true)]
    [TestCase("abc", "a*", true)]
    [TestCase("abc", "abc*", true)]
    [TestCase("abc", "*c", true)]
    [TestCase("abc", "*b", false)]
    [TestCase("abcbc", "*bc", true)]
    [TestCase("d/abc", "d/*", true)]
    [TestCase("d/e/abc", "d/*", false)]
    [TestCase("d/e/abc", "d/*/abc", true)]
    [TestCase("abc", "a?c", true)]
    [TestCase("ac", "a?c", false)]
    [TestCase("a/c/x", "a?c/x", false)]
    // ** at the end, before a slash, and before anything else
    [TestCase("abc", "**", true)]
    [TestCase("abc", "a**", true)]
    [TestCase("abc", "abc**", true)]
    [TestCase("d/e/f", "d/**", true)]
    [TestCase("x/e/f", "d/**", false)]
    [TestCase("foo", "**/foo", true)]
    [TestCase("a/foo", "**/foo", true)]
    [TestCase("a/b/foo", "**/foo", true)]
    [TestCase("a/bfoo", "**/foo", true)]
    [TestCase("xfoo", "**/foo", true)]
    [TestCase("a/foox", "**/foo", false)]
    [TestCase("a/b", "a/**/b", true)]
    [TestCase("a/x/b", "a/**/b", true)]
    [TestCase("a/x/y/b", "a/**/b", true)]
    [TestCase("a/xb", "a/**/b", true)]
    [TestCase("ab", "a/**/b", false)]
    [TestCase("a/b/c", "a/**/", true)]
    [TestCase("a/", "a/**/", false)]
    [TestCase("a", "a/**/", false)]
    [TestCase("abc", "**/", true)]
    [TestCase("a", "a**/*", false)]
    [TestCase("ab", "a**/*", true)]
    [TestCase("a", "**/*", true)]
    [TestCase("a", "a**/", false)]
    [TestCase("a", "?**/", false)]
    [TestCase("ab", "a**/", true)]
    [TestCase("a", "**/", true)]
    [TestCase("a", "**/**/", true)]
    [TestCase("a", "**/a**/", false)]
    [TestCase("/", "/**/", false)]
    [TestCase("/a", "/**/", true)]
    [TestCase("axyb", "a**/b", true)]
    [TestCase("a/x/y/z", "a/**/b", false)]
    [TestCase("a/b/c/b/d", "**/b/*", true)]
    [TestCase("axb", "a**b", false)]
    [TestCase("ab", "a**b", false)]
    [TestCase("ab", "**b", false)]
    // sets
    [TestCase("b", "[abc]", true)]
    [TestCase("d", "[abc]", false)]
    [TestCase("m", "[a-z]", true)]
    [TestCase("5", "[a-z]", false)]
    [TestCase("b", "[!a]", true)]
    [TestCase("a", "[!a]", false)]
    [TestCase("b", "[^a]", true)]
    [TestCase("a", "[^a]", false)]
    [TestCase("5", "[a-c0-9]", true)]
    [TestCase("a/b/x", "a[!x]b/x", false)]
    [TestCase("a/b", "a[/]b", false)]
    [TestCase("-", "[-a]", true)]
    [TestCase("-", "[a-]", true)]
    [TestCase("b", "[a-]", false)]
    [TestCase("-", "[!-a]", false)]
    [TestCase("a", "[!-a]", false)]
    [TestCase("]", "[]", false)]
    [TestCase("a", "[]", false)]
    [TestCase("a]", "[]a]", false)]
    [TestCase("a", "[!]", true)]
    [TestCase("]", "[^]", true)]
    [TestCase("a/b/", "a[!]b/", false)]
    [TestCase("xa]", "[!]a]", true)]
    [TestCase("b", "[b-a]", true)]
    [TestCase("a", "[b-a]", false)]
    [TestCase("-", "[b-a]", false)]
    [TestCase("b", "[a-c-e]", true)]
    [TestCase("d", "[a-c-e]", true)]
    [TestCase("-", "[a-c-e]", false)]
    [TestCase("d", "[e-c-d]", true)]
    [TestCase("c", "[e-a-b]", false)]
    [TestCase(".", "[--0]", true)]
    [TestCase("1", "[--0]", false)]
    [TestCase("a", "[!--0]", true)]
    [TestCase("\\", "[a\\]", true)]
    [TestCase("\\]", "[a\\]]", true)]
    [TestCase("a]", "[a\\]]", true)]
    [TestCase("]", "[a\\]]", false)]
    [TestCase("\\", "[\\-.b", true)]
    [TestCase("b", "[\\-.b", true)]
    [TestCase("-", "[\\-.b", false)]
    [TestCase(".", "[\\-.b", false)]
    [TestCase("]", "[\\-a]", true)]
    [TestCase("b", "[abc", true)]
    [TestCase("d", "[abc", false)]
    [TestCase("bc", "[abc", false)]
    [TestCase("d", "[!abc", true)]
    [TestCase("[", "[", false)]
    // \ makes the next character an ordinary one
    [TestCase("a*", "a\\*", true)]
    [TestCase("ab", "a\\*", false)]
    [TestCase("a", "a\\*", false)]
    [TestCase("?", "\\?", true)]
    [TestCase("x", "\\?", false)]
    [TestCase("[a]", "\\[a]", true)]
    [TestCase("a", "\\A", true)]
    [TestCase("\\", "\\\\", true)]
    [TestCase("a", "a\\", false)]
    [TestCase("a\\", "a\\", false)]
    // either case for the ASCII letters, and for no others
    [TestCase("Old.BAK", "*.bak", true)]
    [TestCase("old.bak", "*.BAK", true)]
    [TestCase("M", "[a-z]", true)]
    [TestCase("m", "[A-Z]", true)]
    [TestCase("\u00E6", "\u00C6", false)]
    [TestCase("\u00E6", "\u00E6", true)]
    [TestCase("@", "`", false)]
    [TestCase("[", "\\{", false)]
    // a leading dot is an ordinary character
    [TestCase(".hidden", "*", true)]
    [TestCase(".hidden", "?hidden", true)]
    [TestCase(".hidden", "[.]hidden", true)]
    // which part of the text the pattern is compared with
    [TestCase("foo", "/foo", true)]
    [TestCase("/foo", "/foo", true)]
    [TestCase("./foo", "/foo", true)]
    [TestCase("././foo", "/foo", true)]
    [TestCase(".//foo", "/foo", true)]
    [TestCase("//foo", "/foo", false)]
    [TestCase("a/foo", "/foo", false)]
    [TestCase("a/foo", "/a/foo", true)]
    [TestCase("a/b/foo", "foo", true)]
    [TestCase("/foo", "foo", true)]
    [TestCase("foo/a", "foo", false)]
    [TestCase("x/a/foo", "a/foo", false)]
    [TestCase("/a/foo", "a/foo", false)]
    [TestCase("build", "build/", false)]
    [TestCase("build", "build**/", false)]
    // an empty text
    [TestCase("", "*", true)]
    [TestCase("", "**", true)]
    [TestCase("", "***", true)]
    [TestCase("", "?", false)]
    [TestCase("", "/", true)]
    [TestCase("", "/*", true)]
    [TestCase("", "/**", true)]
    [TestCase("", "/a", false)]
    [TestCase("", "//", false)]
    [TestCase("", "**/", false)]
    [TestCase("", "[!a]", false)]
    public void IsMatch_FollowsTheRules(string text, string glob, bool expected)
    {
        Assert.That(TnfsIgnoreGlob.IsMatch(text, glob), Is.EqualTo(expected));
    }

    /// <summary>
    /// A pattern with many stars that almost matches a long name is answered at once.
    /// </summary>
    [Test]
    [CancelAfter(10000)]
    public void IsMatch_ManyStars_DoesNotTakeForever()
    {
        string stars = new string('x', 100).Replace("x", "a*");
        string folders = new string('x', 40).Replace("x", "**/a*/");
        string path = new string('x', 300).Replace("x", "aa/");

        Assert.That(TnfsIgnoreGlob.IsMatch(new string('a', 2000), stars + "b"), Is.False);
        Assert.That(TnfsIgnoreGlob.IsMatch(new string('a', 2000), stars), Is.True);
        Assert.That(TnfsIgnoreGlob.IsMatch(path + "c", folders + "b"), Is.False);
        Assert.That(TnfsIgnoreGlob.IsMatch(path + "b", folders + "b"), Is.True);
    }

    /// <summary>
    /// Patterns on both sides of the length up to which the work space is on the stack.
    /// </summary>
    /// <param name="length">The length of the pattern.</param>
    [TestCase(254)]
    [TestCase(255)]
    [TestCase(256)]
    [TestCase(5000)]
    public void IsMatch_LongPatterns_Work(int length)
    {
        string glob = new string('x', length - 1) + "*";

        Assert.That(TnfsIgnoreGlob.IsMatch(new string('X', length + 10), glob), Is.True);
        Assert.That(TnfsIgnoreGlob.IsMatch(new string('X', length - 1), glob), Is.True);
        Assert.That(TnfsIgnoreGlob.IsMatch(new string('X', length - 2), glob), Is.False);
        Assert.That(TnfsIgnoreGlob.IsMatch(new string('X', length - 2) + "y", glob), Is.False);
    }

    /// <summary>
    /// A name and a pattern of normal length are compared without making any object.
    /// </summary>
    [Test]
    public void IsMatch_NormalLength_AllocatesNothing()
    {
        TnfsIgnoreGlob.IsMatch("some/folder/File.BAK", "**/[a-f]*.bak");

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool match = TnfsIgnoreGlob.IsMatch("some/folder/File.BAK", "**/[a-f]*.bak");
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.That(match, Is.True);
        Assert.That(after - before, Is.EqualTo(0));
    }
}
