//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Ndfs.Drivers;

namespace RetroIO.Tests
{
    /// <summary>
    /// The property-description rule, checked on a blank image of every layout: every property key
    /// a driver has is described exactly once, a real file's values pass their own descriptions'
    /// checks, every key described as changeable really changes in place through the one general
    /// call (and stays changed on the saved image), and a key described as not changeable is
    /// refused without touching the disk.
    /// </summary>
    [TestFixture]
    public class PropertyDescriptionRuleTests
    {
        // The NDFS provider, for the test of its biggest disk in BlankImageStreamTests.
        internal static int LastProvider => AllProviders().Length - 1;

        private static IFileSystemDriverProvider[] AllProviders()
        {
            return new IFileSystemDriverProvider[]
            {
                new V7DriverProvider(),
                new CommodoreDiskDriverProvider(),
                new AmigaFloppyDriverProvider(),
                new AtariFloppyDriverProvider(),
                new AtariMsaDriverProvider(),
                new AtariStxDriverProvider(),
                new G64DriverProvider(),
                new AtariHardDiskDriverProvider(),
                new AmigaHardDiskDriverProvider(),
                new CmdHdDriverProvider(),
                new CpmDriverProvider(),
                new AmigaUnixBootDriverProvider(),
                new AmigaUnixTapeDriverProvider(),
                new CpioDriverProvider(),
                new LhaDriverProvider(),
                new LzxDriverProvider(),
                new DmsDriverProvider(),
                new ZipDriverProvider(),
                new CrtDriverProvider(),
                new DragonDmkDriverProvider(),
                new DragonDskDriverProvider(),
                new DragonVdkDriverProvider(),
                new FfsDriverProvider(),
                new P00DriverProvider(),
                new PcFloppyDriverProvider(),
                new PrgDriverProvider(),
                new S5DriverProvider(),
                new T64DriverProvider(),
                new TapDriverProvider(),
                new NdfsDriverProvider(),
            };
        }

        private static IEnumerable<TestCaseData> Layouts()
        {
            IFileSystemDriverProvider[] providers = AllProviders();
            for (int p = 0; p < providers.Length; p++)
            {
                if (providers[p] is IBlankImageProvider blank)
                {
                    IReadOnlyList<BlankImageLayout> layouts = blank.BlankLayouts;
                    for (int i = 0; i < layouts.Count; i++)
                    {
                        yield return new TestCaseData(p, layouts[i].Id).SetName("Descriptions " + layouts[i].Id);
                    }
                }
            }
        }

        [TestCaseSource(nameof(Layouts))]
        public void EveryKey_IsDescribedOnce_AndRealValuesPassTheirChecks(int providerIndex, string layoutId)
        {
            IBlankImageProvider blank = (IBlankImageProvider)AllProviders()[providerIndex];
            IFileSystemDriver driver = blank.Mount(BlankImageStream.Create(blank, layoutId), false, layoutId);
            if (driver is not IExtendedAttributeSupport support)
            {
                Assert.Ignore("no file properties");
                return;
            }

            FileSystemCapabilities caps = support.GetCapabilities();
            string problems = string.Empty;
            for (int i = 0; i < caps.SupportedPropertyKeys.Length; i++)
            {
                int count = 0;
                for (int d = 0; d < caps.PropertyDescriptions.Count; d++)
                {
                    if (caps.PropertyDescriptions[d].Id == caps.SupportedPropertyKeys[i])
                    {
                        count++;
                    }
                }

                if (count != 1)
                {
                    problems += " " + caps.SupportedPropertyKeys[i] + " described " + count + " times;";
                }
            }

            for (int d = 0; d < caps.PropertyDescriptions.Count; d++)
            {
                OptionDescription description = caps.PropertyDescriptions[d];
                if (Array.IndexOf(caps.SupportedPropertyKeys, description.Id) < 0)
                {
                    problems += " " + description.Id + " described but not a key;";
                }

                if (string.IsNullOrWhiteSpace(description.Label) || string.IsNullOrWhiteSpace(description.Description))
                {
                    problems += " " + description.Id + " has no label or no meaning;";
                }

                if (description.ChoiceLabels.Count != 0 && description.ChoiceLabels.Count != description.Choices.Count)
                {
                    problems += " " + description.Id + " has " + description.ChoiceLabels.Count + " labels for " + description.Choices.Count + " choices;";
                }
            }

            // A value people read in another form is not a bare number. A machine can only see this
            // for dates, by the key's name; flags and coded words need a reader.
            for (int d = 0; d < caps.PropertyDescriptions.Count; d++)
            {
                OptionDescription description = caps.PropertyDescriptions[d];
                if (description.Id.Contains("date", StringComparison.OrdinalIgnoreCase) && description.Kind != OptionKind.Date)
                {
                    problems += " " + description.Id + " is a date but described as " + description.Kind + ";";
                }

                if (description.Hint.Length > 0 && description.Check(description.Hint) != null)
                {
                    problems += " " + description.Id + " has a hint its own check refuses;";
                }
            }

            Assert.That(problems, Is.Empty);

            using DriverFileSource source = new DriverFileSource(driver, layoutId, string.Empty, false);
            string path = FirstFolder(driver) + TestFile(driver);
            source.WriteAsync(path, new MemoryStream(Data())).GetAwaiter().GetResult();
            IReadOnlyDictionary<string, string> values = source.GetPropertiesAsync(path).GetAwaiter().GetResult();
            string refused = string.Empty;
            for (int d = 0; d < caps.PropertyDescriptions.Count; d++)
            {
                OptionDescription description = caps.PropertyDescriptions[d];
                string? problem = description.Check(values[description.Id]);
                if (problem != null)
                {
                    refused += " " + description.Id + "=" + values[description.Id] + " (" + problem + ");";
                }
            }

            Assert.That(refused, Is.Empty, "values read from a real file must pass their own descriptions");
        }

        [TestCaseSource(nameof(Layouts))]
        public void ChangeableKeys_ChangeInPlace_AndStayChangedOnTheImage(int providerIndex, string layoutId)
        {
            IBlankImageProvider blank = (IBlankImageProvider)AllProviders()[providerIndex];
            BlankImageStream stream = BlankImageStream.Create(blank, layoutId);
            IFileSystemDriver driver = blank.Mount(stream, false, layoutId);
            if (driver is not IExtendedAttributeSupport support)
            {
                Assert.Ignore("no file properties");
                return;
            }

            IReadOnlyList<OptionDescription> descriptions = support.GetCapabilities().PropertyDescriptions;
            Dictionary<string, string> wanted = new Dictionary<string, string>(StringComparer.Ordinal);
            string path = FirstFolder(driver) + TestFile(driver);
            using (DriverFileSource source = new DriverFileSource(driver, layoutId, string.Empty, false))
            {
                source.WriteAsync(path, new MemoryStream(Data())).GetAwaiter().GetResult();
                IReadOnlyDictionary<string, string> before = source.GetPropertiesAsync(path).GetAwaiter().GetResult();
                for (int d = 0; d < descriptions.Count; d++)
                {
                    if (descriptions[d].CanChange)
                    {
                        wanted[descriptions[d].Id] = Changed(descriptions[d], before[descriptions[d].Id]);
                    }
                }

                if (wanted.Count == 0)
                {
                    Assert.Ignore("no property can be changed in place");
                    return;
                }

                source.SetPropertiesAsync(path, wanted).GetAwaiter().GetResult();
            }

            // Read back from the saved image bytes, so a change made only in memory is caught.
            IFileSystemDriver reread = blank.Mount(stream.Reopen(writable: false), true, layoutId);
            using DriverFileSource check = new DriverFileSource(reread, layoutId, string.Empty, true);
            IReadOnlyDictionary<string, string> after = check.GetPropertiesAsync(path).GetAwaiter().GetResult();
            Assert.That(check.OpenReadAsync(path).GetAwaiter().GetResult().Length, Is.GreaterThanOrEqualTo(Data().Length), "the file is still there");
            string wrong = string.Empty;
            using (IEnumerator<KeyValuePair<string, string>> e = wanted.GetEnumerator())
            {
                while (e.MoveNext())
                {
                    if (after[e.Current.Key] != e.Current.Value)
                    {
                        wrong += " " + e.Current.Key + " wanted " + e.Current.Value + " got " + after[e.Current.Key] + ";";
                    }
                }
            }

            Assert.That(wrong, Is.Empty);
        }

        [TestCaseSource(nameof(Layouts))]
        public void UnchangeableKeysAndBadValues_AreRefused_AndNothingChanges(int providerIndex, string layoutId)
        {
            IBlankImageProvider blank = (IBlankImageProvider)AllProviders()[providerIndex];
            IFileSystemDriver driver = blank.Mount(BlankImageStream.Create(blank, layoutId), false, layoutId);
            if (driver is not IExtendedAttributeSupport support)
            {
                Assert.Ignore("no file properties");
                return;
            }

            IReadOnlyList<OptionDescription> descriptions = support.GetCapabilities().PropertyDescriptions;
            using DriverFileSource source = new DriverFileSource(driver, layoutId, string.Empty, false);
            string path = FirstFolder(driver) + TestFile(driver);
            source.WriteAsync(path, new MemoryStream(Data())).GetAwaiter().GetResult();
            IReadOnlyDictionary<string, string> before = source.GetPropertiesAsync(path).GetAwaiter().GetResult();
            int tried = 0;
            for (int d = 0; d < descriptions.Count; d++)
            {
                OptionDescription description = descriptions[d];
                Dictionary<string, string> change = new Dictionary<string, string>(StringComparer.Ordinal);
                FileSourceError expected;
                if (!description.CanChange)
                {
                    change[description.Id] = before[description.Id];
                    expected = FileSourceError.NotSupported;
                }
                else if (description.Kind == OptionKind.Flag || description.Kind == OptionKind.Choice || (description.Kind == OptionKind.Number && description.Maximum != long.MaxValue))
                {
                    change[description.Id] = description.Kind == OptionKind.Number
                        ? (description.Maximum + 1).ToString(CultureInfo.InvariantCulture)
                        : "not-a-choice";
                    expected = FileSourceError.InvalidValue;
                }
                else
                {
                    continue;
                }

                tried++;
                FileSourceException? error = null;
                try
                {
                    source.SetPropertiesAsync(path, change).GetAwaiter().GetResult();
                }
                catch (FileSourceException e)
                {
                    error = e;
                }

                Assert.That(error, Is.Not.Null, description.Id + " = " + change[description.Id] + " must be refused");
                Assert.That(error!.Error, Is.EqualTo(expected), description.Id);
            }

            if (tried == 0)
            {
                Assert.Ignore("nothing to refuse");
                return;
            }

            IReadOnlyDictionary<string, string> after = source.GetPropertiesAsync(path).GetAwaiter().GetResult();
            using IEnumerator<KeyValuePair<string, string>> pairs = before.GetEnumerator();
            while (pairs.MoveNext())
            {
                Assert.That(after[pairs.Current.Key], Is.EqualTo(pairs.Current.Value), pairs.Current.Key + " must not change after a refusal");
            }
        }

        // An allowed value different from the current one: a flag flips, a choice moves to the next
        // choice, a number flips its lowest bit (kept inside its range), text becomes a short
        // different word that fits the limits.
        private static string Changed(OptionDescription description, string current)
        {
            switch (description.Kind)
            {
                case OptionKind.Flag:
                    return current == "true" ? "false" : "true";
                case OptionKind.Choice:
                    int at = 0;
                    for (int i = 0; i < description.Choices.Count; i++)
                    {
                        if (description.Choices[i] == current)
                        {
                            at = i;
                        }
                    }

                    return description.Choices[(at + 1) % description.Choices.Count];
                case OptionKind.Number:
                    long value = long.Parse(current, CultureInfo.InvariantCulture) ^ 1;
                    if (value > description.Maximum)
                    {
                        value -= 2;
                    }

                    return value.ToString(CultureInfo.InvariantCulture);
                case OptionKind.Text:
                    // The description's own example first, for a text with a form of its own.
                    string[] candidates = { description.Hint, "NEWVAL", "OTHER" };
                    for (int i = 0; i < candidates.Length; i++)
                    {
                        if (candidates[i].Length > 0 && candidates[i] != current && description.Check(candidates[i]) == null)
                        {
                            return candidates[i];
                        }
                    }

                    Assert.Fail("no allowed changed value for " + description.Id + "; give it a Hint");
                    return current;
                case OptionKind.Date:
                    return "1994-06-06T12:30:30";
                default:
                    Assert.Fail("no changed value for " + description.Id + " (" + description.Kind + "); add one to this test");
                    return current;
            }
        }

        private static byte[] Data()
        {
            byte[] data = new byte[700];
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (byte)(i * 5 + 3);
            }

            return data;
        }

        private static string TestFile(IFileSystemDriver driver) => "TEST" + driver.ExtensionSeparator + "DAT";

        // The first folder of a blank disk (the SYSTEM user of an NDFS disk), or the root.
        private static string FirstFolder(IFileSystemDriver driver)
        {
            DirectoryEntry[] entries = driver.ListDirectory("/");
            for (int i = 0; i < entries.Length; i++)
            {
                if (entries[i].Metadata.IsDirectory)
                {
                    return "/" + entries[i].Name + "/";
                }
            }

            return "/";
        }
    }
}
