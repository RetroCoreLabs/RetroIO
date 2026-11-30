//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Reflection;
using NUnit.Framework;

namespace RetroIO.Tests.Econet;

/// <summary>
/// Every test that talks to a real Acorn file server must be [Explicit], so it runs only when it
/// is named.
/// </summary>
/// <remarks>
/// On 2026-11-30 Level3ExamineCaptureTests ran in an ordinary local Econet test run and deleted
/// files on the real Level 3 server in BeebEm. A category alone does not stop a test from running.
/// </remarks>
[TestFixture]
public sealed class RealServerTestsAreExplicitTests
{
    private const string RealServerCategory = "NeedsRealAcornServer";

    [Test]
    public void EveryTestInTheRealServerCategory_IsExplicit()
    {
        Type[] types = typeof(RealServerTestsAreExplicitTests).Assembly.GetTypes();
        string missing = string.Empty;
        for (int t = 0; t < types.Length; t++)
        {
            bool typeInCategory = HasCategory(types[t].GetCustomAttributes<CategoryAttribute>(true));
            bool typeExplicit = types[t].GetCustomAttribute<ExplicitAttribute>(true) != null;
            MethodInfo[] methods = types[t].GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
            for (int m = 0; m < methods.Length; m++)
            {
                bool inCategory = typeInCategory || HasCategory(methods[m].GetCustomAttributes<CategoryAttribute>(true));
                if (!inCategory)
                    continue;

                bool isExplicit = typeExplicit || methods[m].GetCustomAttribute<ExplicitAttribute>(true) != null;
                if (!isExplicit)
                    missing += types[t].Name + "." + methods[m].Name + " ";
            }
        }

        Assert.That(missing, Is.Empty, "tests in category " + RealServerCategory + " without [Explicit]");
    }

    private static bool HasCategory(System.Collections.Generic.IEnumerable<CategoryAttribute> attributes)
    {
        using System.Collections.Generic.IEnumerator<CategoryAttribute> e = attributes.GetEnumerator();
        while (e.MoveNext())
        {
            if (e.Current.Name == RealServerCategory)
                return true;
        }

        return false;
    }
}
