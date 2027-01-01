//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;

namespace RetroIO.Tests
{
    /// <summary>
    /// Fails when a source file that holds work of others and the notices of its package do not name each other.
    /// </summary>
    /// <remarks>
    /// Such a file points at the notices in its first lines. The notices list the file below a line that ends in "used in src/:" (or
    /// another folder), and the project file puts the notices into the package.
    /// </remarks>
    [TestFixture]
    public class ThirdPartyNoticesTests
    {
        private const string NoticesFile = "THIRD-PARTY-NOTICES.txt";
        private const string ListStart = "  used in ";

        // The part of a source file that is searched for the pointer.
        private const int HeadLines = 20;

        /// <summary>
        /// Every file that points at the notices is listed in them.
        /// </summary>
        [Test]
        public void EveryFileThatPointsAtTheNotices_IsListedInThem()
        {
            StringBuilder problems = new StringBuilder();
            int pointing = 0;
            string[] packages = Packages();
            for (int i = 0; i < packages.Length; i++)
            {
                List<string> listed = ListedFiles(packages[i]);
                AddPointing(packages[i], "src", "*.cs", listed, problems, ref pointing);
                AddPointing(packages[i], "scripts", "*.js", listed, problems, ref pointing);
            }

            Assert.That(problems.ToString(), Is.Empty);
            Assert.That(pointing, Is.GreaterThanOrEqualTo(7), "Too few files were found: the search is broken, or their first lines were replaced.");
        }

        /// <summary>
        /// Every file the notices list exists and points back at them.
        /// </summary>
        [Test]
        public void EveryFileInTheNotices_IsThereAndPointsAtThem()
        {
            StringBuilder problems = new StringBuilder();
            string[] packages = Packages();
            for (int i = 0; i < packages.Length; i++)
            {
                List<string> listed = ListedFiles(packages[i]);
                for (int k = 0; k < listed.Count; k++)
                {
                    string path = Path.Combine(packages[i], listed[k]);
                    if (!File.Exists(path))
                    {
                        problems.Append(path).AppendLine(" is in the notices and is not there.");
                    }
                    else if (!PointsAtNotices(path))
                    {
                        problems.Append(path).AppendLine(" is in the notices, and its first lines do not say so.");
                    }
                }
            }

            Assert.That(problems.ToString(), Is.Empty);
        }

        /// <summary>
        /// Every notices file goes into its package, and the licences the package declares are the ones the notices hold.
        /// </summary>
        [Test]
        public void EveryNoticesFile_IsInItsPackage()
        {
            StringBuilder problems = new StringBuilder();
            int found = 0;
            string[] packages = Packages();
            for (int i = 0; i < packages.Length; i++)
            {
                string path = Path.Combine(packages[i], NoticesFile);
                if (!File.Exists(path))
                {
                    continue;
                }

                found++;
                string name = Path.GetFileName(packages[i]);
                string project = File.ReadAllText(Path.Combine(packages[i], "src", name + ".csproj"));
                if (!project.Contains("<None Include=\"..\\" + NoticesFile + "\" Pack=\"true\"", StringComparison.Ordinal))
                {
                    problems.Append(name).AppendLine(" does not put its notices into the package.");
                }

                bool berkeleyText = File.ReadAllText(path).Contains("Redistribution and use in source and binary forms", StringComparison.Ordinal);
                if (berkeleyText != project.Contains("<PackageLicenseExpression>MIT AND BSD-3-Clause</PackageLicenseExpression>", StringComparison.Ordinal))
                {
                    problems.Append(name).AppendLine(" declares other licences than its notices hold.");
                }
            }

            Assert.That(problems.ToString(), Is.Empty);
            Assert.That(found, Is.GreaterThanOrEqualTo(3), "Too few notices files were found: the search is broken.");
        }

        private static void AddPointing(string package, string folder, string pattern, List<string> listed, StringBuilder problems, ref int pointing)
        {
            string root = Path.Combine(package, folder);
            if (!Directory.Exists(root))
            {
                return;
            }

            string[] files = Directory.GetFiles(root, pattern, SearchOption.AllDirectories);
            for (int i = 0; i < files.Length; i++)
            {
                string name = Path.GetRelativePath(package, files[i]).Replace('\\', '/');
                if (name.StartsWith("src/obj/", StringComparison.Ordinal) || name.StartsWith("src/bin/", StringComparison.Ordinal) || !PointsAtNotices(files[i]))
                {
                    continue;
                }

                pointing++;
                if (!listed.Contains(name))
                {
                    problems.Append(name).Append(" points at the notices of ").Append(Path.GetFileName(package)).AppendLine(", which do not list it.");
                }
            }
        }

        // The files below each "used in <folder>/:" line, as paths from the package folder.
        private static List<string> ListedFiles(string package)
        {
            List<string> files = new List<string>();
            string path = Path.Combine(package, NoticesFile);
            if (!File.Exists(path))
            {
                return files;
            }

            string[] lines = File.ReadAllLines(path);
            string folder = string.Empty;
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].StartsWith(ListStart, StringComparison.Ordinal) && lines[i].EndsWith("/:", StringComparison.Ordinal))
                {
                    folder = lines[i].Substring(ListStart.Length).TrimEnd(':');
                }
                else if (!lines[i].StartsWith("    ", StringComparison.Ordinal))
                {
                    folder = string.Empty;
                }
                else if (folder.Length != 0)
                {
                    files.Add(folder + lines[i].Trim());
                }
            }

            return files;
        }

        private static bool PointsAtNotices(string path)
        {
            using StreamReader reader = new StreamReader(path);
            for (int i = 0; i < HeadLines; i++)
            {
                string? line = reader.ReadLine();
                if (line == null)
                {
                    return false;
                }

                if (line.StartsWith("//", StringComparison.Ordinal) && line.Contains(NoticesFile, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        // The folders of the packages: those beside this test project's parent that have a project in src.
        private static string[] Packages()
        {
            DirectoryInfo? folder = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (folder != null && !Directory.Exists(Path.Combine(folder.FullName, "RetroIO.Storage.Formats")))
            {
                folder = folder.Parent;
            }

            Assert.That(folder, Is.Not.Null, "The source folder was not found above " + TestContext.CurrentContext.TestDirectory);
            string[] all = Directory.GetDirectories(folder!.FullName, "RetroIO.*");
            List<string> packages = new List<string>();
            for (int i = 0; i < all.Length; i++)
            {
                if (File.Exists(Path.Combine(all[i], "src", Path.GetFileName(all[i]) + ".csproj")))
                {
                    packages.Add(all[i]);
                }
            }

            return packages.ToArray();
        }
    }
}
