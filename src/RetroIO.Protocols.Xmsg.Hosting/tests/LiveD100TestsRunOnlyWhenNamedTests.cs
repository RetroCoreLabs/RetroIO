//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Reflection;
using Xunit;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// The tests against the live D100 machine run only when they are named, never in an ordinary run.
    /// </summary>
    public sealed class LiveD100TestsRunOnlyWhenNamedTests
    {
        private const string Name = nameof(CosmosFileSourceLiveTests.WrongPassword_IsLoginRefused);

        [Theory]
        [InlineData(null, false)]
        [InlineData("", false)]
        [InlineData("WrongPassword", false)]
        [InlineData("Write_Read_Delete_RoundTrip", false)]
        [InlineData(Name, true)]
        [InlineData("Write_Read_Delete_RoundTrip; " + Name, true)]
        public void ATestRuns_OnlyWhenItsWholeNameIsGiven(string? names, bool runs)
        {
            Assert.Equal(runs, LiveD100FactAttribute.IsNamed(Name, names));
        }

        [Fact]
        public void EveryLiveTest_HasTheAttribute_WhichKnowsItsOwnName()
        {
            MethodInfo[] methods = typeof(CosmosFileSourceLiveTests).GetMethods(
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            Assert.NotEmpty(methods);
            for (int i = 0; i < methods.Length; i++)
            {
                // The data, not the attribute itself: making the attribute probes D100 when the test is named.
                CustomAttributeData? found = null;
                System.Collections.Generic.IList<CustomAttributeData> all = methods[i].GetCustomAttributesData();
                for (int a = 0; a < all.Count; a++)
                {
                    if (typeof(FactAttribute).IsAssignableFrom(all[a].AttributeType))
                    {
                        found = all[a];
                    }
                }

                Assert.NotNull(found);
                Assert.Equal(typeof(LiveD100FactAttribute), found.AttributeType);
                Assert.Equal(methods[i].Name, found.ConstructorArguments[0].Value);
            }
        }
    }
}
