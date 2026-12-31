//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using NUnit.Framework;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Checks that <see cref="StressMemory.Reachable"/>, which the stress tests' leak check decides on, sees what an object keeps.
    /// </summary>
    [TestFixture]
    public class StressMemoryTests
    {
        // Kept from a static field, as a cache in the code under test would be.
        private static readonly List<byte[]> StaticKeep = new List<byte[]>(4);

        /// <summary>
        /// One kept 256-byte array is one more object and 256 more data bytes.
        /// </summary>
        [Test]
        public void AnArrayKeptByTheRoot_IsCountedExactly()
        {
            Holder holder = new Holder();
            HeldGraph before = StressMemory.Reachable(new object?[] { holder }, System.Array.Empty<System.Reflection.Assembly>());
            holder.Kept.Add(new byte[256]);
            HeldGraph after = StressMemory.Reachable(new object?[] { holder }, System.Array.Empty<System.Reflection.Assembly>());

            Assert.That(after.Objects - before.Objects, Is.EqualTo(1));
            Assert.That(after.DataBytes - before.DataBytes, Is.EqualTo(256));
        }

        /// <summary>
        /// Something kept in a static field of a walked assembly is seen, and an unrelated object that is not reachable is not.
        /// </summary>
        [Test]
        public void AnArrayKeptInAStaticField_IsSeen_AndAnUnrelatedOneIsNot()
        {
            System.Reflection.Assembly[] walked = new System.Reflection.Assembly[] { typeof(StressMemoryTests).Assembly };
            Holder holder = new Holder();
            HeldGraph before = StressMemory.Reachable(new object?[] { holder }, walked);
            byte[] unrelated = new byte[1000];
            HeldGraph same = StressMemory.Reachable(new object?[] { holder }, walked);
            StaticKeep.Add(new byte[512]);
            try
            {
                HeldGraph after = StressMemory.Reachable(new object?[] { holder }, walked);
                Assert.That(same, Is.EqualTo(before));
                Assert.That(after.Objects - before.Objects, Is.EqualTo(1));
                Assert.That(after.DataBytes - before.DataBytes, Is.EqualTo(512));
            }
            finally
            {
                StaticKeep.Clear();
                System.GC.KeepAlive(unrelated);
            }
        }

        /// <summary>
        /// A reference held inside a struct inside an array (as in a Dictionary's entries) is followed.
        /// </summary>
        [Test]
        public void AValueInADictionary_IsSeen()
        {
            Holder holder = new Holder();
            HeldGraph before = StressMemory.Reachable(new object?[] { holder }, System.Array.Empty<System.Reflection.Assembly>());
            holder.ByName["a"] = new byte[100];
            HeldGraph after = StressMemory.Reachable(new object?[] { holder }, System.Array.Empty<System.Reflection.Assembly>());

            // The dictionary grows its bucket and entry arrays on the first add, so only the lower bound is fixed: the array and its 100 bytes.
            Assert.That(after.Objects - before.Objects, Is.GreaterThanOrEqualTo(1));
            Assert.That(after.DataBytes - before.DataBytes, Is.GreaterThanOrEqualTo(100));
        }

        private sealed class Holder
        {
            // Room for a few entries from the start, so adding one does not replace the list's own array.
            public List<byte[]> Kept { get; } = new List<byte[]>(4);

            public Dictionary<string, byte[]> ByName { get; } = new Dictionary<string, byte[]>();
        }
    }
}
