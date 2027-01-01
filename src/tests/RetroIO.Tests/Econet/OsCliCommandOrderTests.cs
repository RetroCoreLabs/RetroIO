//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.Text;
using NUnit.Framework;
using RetroIO.Protocols.Econet.FileServer.Commands;
using RetroIO.Protocols.Econet.FileServer.Dispatch;
using RetroIO.Protocols.Econet.Protocol.FileServer;

namespace RetroIO.Tests.Econet;

/// <summary>
/// The command table registers the Level 3 commands first and the RetroSrv extensions after them
/// (2026-12-01). Every abbreviation must still pick the command it picked in the order used before.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class OsCliCommandOrderTests
{
    // The registration order used until 2026-12-01, top-down, kept here as the old side of the list.
    private static OsCliCommandRegistry BuildOldOrder(EconetFsTestHarness harness)
    {
        OsCliCommandRegistry registry = new OsCliCommandRegistry();
        registry.Register(new LoginCommand("I AM", 2));
        registry.Register(new LoginCommand("IAM", 3));
        registry.Register(new LoginCommand("LOGIN", 4));
        registry.Register(new LoginCommand("LOGON", 5));
        registry.Register(new ByeCommand(harness.Context));
        registry.Register(new CatCommand("CAT", 2));
        registry.Register(new CatCommand(".", 1));
        registry.Register(new LoadCommand());
        registry.Register(new SaveCommand());
        registry.Register(new CdirCommand());
        registry.Register(new OsCliRedirectCommand("DELETE", 3, FileServerOpcodes.Delete));
        registry.Register(new OsCliRedirectCommand("INFO", 1, FileServerOpcodes.GetObjectInfo));
        registry.Register(new OsCliRedirectCommand("EX", 2, FileServerOpcodes.Examine));
        registry.Register(new OsCliRedirectCommand("CREATE", 6, FileServerOpcodes.CreateFile));
        registry.Register(new OsCliRedirectCommand("BUILD", 5, FileServerOpcodes.CreateFile));
        registry.Register(new AccessCommand());
        registry.Register(new PassCommand());
        registry.Register(new RenameCommand());
        registry.Register(new FsListCommand(harness.Context));
        registry.Register(new LibCommand());
        registry.Register(new DirCommand("DIR", 3, forcedArgument: null));
        registry.Register(new DirCommand("DIR^", 4, forcedArgument: "^"));
        registry.Register(new SdiscCommand());
        registry.Register(new CopyCommand());
        registry.Register(new SetLibCommand());
        registry.Register(new SetHomeCommand());
        registry.Register(new SetPassCommand());
        registry.Register(new FlogCommand("FLOG", 3));
        registry.Register(new FlogCommand("LOGOFF", 5));
        registry.Register(new SetDiscMaskCommand("DISCMASK"));
        registry.Register(new SetDiscMaskCommand("DISKMASK"));
        registry.Register(new PrivCommand());
        registry.Register(new NewUserCommand());
        registry.Register(new RemUserCommand());
        return registry;
    }

    private static readonly string[] Names =
    [
        "I AM", "IAM", "LOGIN", "LOGON", "BYE", "CAT", ".", "LOAD", "SAVE", "CDIR", "DELETE", "INFO",
        "EX", "CREATE", "BUILD", "ACCESS", "PASS", "RENAME", "FSLIST", "LIB", "DIR", "DIR^", "SDISC",
        "COPY", "SETLIB", "SETHOME", "SETPASS", "FLOG", "LOGOFF", "DISCMASK", "DISKMASK", "PRIV",
        "NEWUSER", "REMUSER",
    ];

    private static string Describe(OsCliCommandRegistry registry, string typed)
    {
        if (!registry.TryResolve(typed, out IOsCliCommand? command, out string argument) || command == null)
            return "(none)";

        return command.GetType().Name + " " + command.Name + " [" + argument + "]";
    }

    [Test]
    public void EveryAbbreviation_PicksTheSameCommandAsBefore()
    {
        EconetFsTestHarness harness = new EconetFsTestHarness();
        OsCliCommandRegistry oldOrder = BuildOldOrder(harness);
        OsCliCommandRegistry newOrder = OsCliCommandTable.Build(harness.Context);

        // Every prefix of every name, typed alone, with a dot, with a dot and an argument, and with
        // a space and an argument, upper and lower case.
        List<string> typed = new List<string>();
        for (int n = 0; n < Names.Length; n++)
        {
            string name = Names[n];
            for (int length = 1; length <= name.Length; length++)
            {
                string prefix = name.Substring(0, length);
                typed.Add(prefix);
                typed.Add(prefix + ".");
                typed.Add(prefix + ".X");
                typed.Add(prefix + " X");
                typed.Add(prefix.ToLowerInvariant() + ".");
            }
        }

        StringBuilder differences = new StringBuilder();
        int resolved = 0;
        for (int i = 0; i < typed.Count; i++)
        {
            string before = Describe(oldOrder, typed[i]);
            string after = Describe(newOrder, typed[i]);
            if (before != "(none)")
                resolved++;

            if (before != after)
                differences.Append('*').Append(typed[i]).Append(": before ").Append(before).Append(", now ").Append(after).Append('\n');
        }

        Assert.That(newOrder.Count, Is.EqualTo(oldOrder.Count));
        Assert.That(resolved, Is.GreaterThan(Names.Length), "the list must actually resolve commands");
        Assert.That(differences.ToString(), Is.Empty);
    }

    [Test]
    public void TheLevel3Commands_ComeFirst_AndEveryOtherIsAnExtension()
    {
        EconetFsTestHarness harness = new EconetFsTestHarness();
        OsCliCommandRegistry registry = OsCliCommandTable.Build(harness.Context);
        string[] level3 = ["DELETE", "INFO", "DIR", "SDISC", "CDIR", "ACCESS", "PASS", "I AM", "BYE", "NEWUSER", "PRIV", "LIB", "REMUSER", "RENAME"];

        for (int i = 0; i < level3.Length; i++)
        {
            Assert.That(registry.TryResolve(level3[i], out IOsCliCommand? command, out _), Is.True, level3[i]);
            Assert.That(command!.Origin, Is.EqualTo(CommandOrigin.Level3), level3[i]);
        }

        string[] extensions = ["IAM", "LOGIN", "LOGON", "CAT", ".", "LOAD", "SAVE", "EX", "CREATE", "BUILD", "FSLIST", "DIR^", "COPY", "SETLIB", "SETHOME", "SETPASS", "FLOG", "LOGOFF", "DISCMASK", "DISKMASK"];
        for (int i = 0; i < extensions.Length; i++)
        {
            Assert.That(registry.TryResolve(extensions[i], out IOsCliCommand? command, out _), Is.True, extensions[i]);
            Assert.That(command!.Origin, Is.EqualTo(CommandOrigin.Extension), extensions[i]);
        }

        Assert.That(registry.Count, Is.EqualTo(level3.Length + extensions.Length));
    }
}
