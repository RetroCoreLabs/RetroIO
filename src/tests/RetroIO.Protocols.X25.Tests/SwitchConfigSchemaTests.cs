//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using RetroIO.Protocols.X25.Switch;

namespace RetroIO.Protocols.X25.Tests
{
    /// <summary>
    /// Tests that the description of the switch configuration file (what RetroAdmin builds its editor from) covers
    /// every key the switch reads.
    /// </summary>
    [TestFixture]
    public class SwitchConfigSchemaTests
    {
        // Words in the loader's source that are VALUES or section names, not keys. A new word in the loader that is
        // neither here nor in the schema fails the first test, so it has to be described (or listed here) first.
        private static readonly string[] s_notKeys =
        {
            "as_received", "dial", "dte", "false", "ini", "initiator", "internal", "international", "listen", "local",
            "national", "network", "no", "none", "path", "responder", "rtscts", "switch", "trunk", "true", "xot", "yes",
            "src", "dst",
        };

        [Test]
        public void EveryWordTheLoaderReads_IsAKeyInTheSchema_OrAKnownValue()
        {
            string source = File.ReadAllText(LoaderSourcePath());
            MatchCollection words = Regex.Matches(source, "\"([a-z][a-z_0-9]*)\"");
            List<string> missing = new List<string>();
            for (int i = 0; i < words.Count; i++)
            {
                string word = words[i].Groups[1].Value;
                if (Array.IndexOf(s_notKeys, word) >= 0 || IsKeyAnywhere(word) || missing.Contains(word))
                {
                    continue;
                }

                missing.Add(word);
            }

            Assert.That(missing, Is.Empty, "the loader reads these, but SwitchConfigSchema does not describe them");
        }

        [Test]
        public void EveryKeyInTheSchema_IsReadByTheLoader()
        {
            string source = File.ReadAllText(LoaderSourcePath());
            List<string> unread = new List<string>();
            for (int s = 0; s < SwitchConfigSchema.Sections.Count; s++)
            {
                SwitchConfigSectionKind section = SwitchConfigSchema.Sections[s];
                if (!source.Contains("\"" + section.Kind + (section.Numbered ? ".\"" : "\""), StringComparison.Ordinal))
                {
                    unread.Add("[" + section.Kind + "]");
                }

                for (int k = 0; k < section.Keys.Length; k++)
                {
                    if (!source.Contains("\"" + section.Keys[k].Key + "\"", StringComparison.Ordinal))
                    {
                        unread.Add(section.Kind + "." + section.Keys[k].Key);
                    }
                }
            }

            Assert.That(unread, Is.Empty, "the schema describes these, but the loader never reads them");
        }

        [Test]
        public void FindSection_KnowsNumberedAndSingleSections_AndRefusesTheRest()
        {
            Assert.That(SwitchConfigSchema.FindSection("switch", out int n)!.Kind, Is.EqualTo("switch"));
            Assert.That(n, Is.EqualTo(-1));
            Assert.That(SwitchConfigSchema.FindSection("port.3", out n)!.Kind, Is.EqualTo("port"));
            Assert.That(n, Is.EqualTo(3));
            Assert.That(SwitchConfigSchema.FindSection("port", out _), Is.Null, "a port section needs its number");
            Assert.That(SwitchConfigSchema.FindSection("switch.1", out _), Is.Null);
            Assert.That(SwitchConfigSchema.FindSection("user.16", out _), Is.Null, "the switch reads users 0 to 15");
            Assert.That(SwitchConfigSchema.FindSection("colour", out _), Is.Null);
        }

        [Test]
        public void OnlyTheUserPassword_IsSecret()
        {
            for (int s = 0; s < SwitchConfigSchema.Sections.Count; s++)
            {
                SwitchConfigSectionKind section = SwitchConfigSchema.Sections[s];
                for (int k = 0; k < section.Keys.Length; k++)
                {
                    bool expected = section.Kind == "user" && section.Keys[k].Key == "password";
                    Assert.That(section.Keys[k].Secret, Is.EqualTo(expected), section.Kind + "." + section.Keys[k].Key);
                }
            }
        }

        private static bool IsKeyAnywhere(string word)
        {
            for (int s = 0; s < SwitchConfigSchema.Sections.Count; s++)
            {
                SwitchConfigSectionKind section = SwitchConfigSchema.Sections[s];
                if (section.Kind == word || section.Find(word) != null)
                {
                    return true;
                }
            }

            return false;
        }

        private static string LoaderSourcePath()
        {
            // bin/Release/net10.0 -> the test project -> tests -> src
            string src = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            string path = Path.Combine(src, "RetroIO.Protocols.X25.Switch", "src", "SwitchConfigLoader.cs");
            Assert.That(File.Exists(path), Is.True, "loader source not found at " + path);
            return path;
        }
    }
}
