//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Api.Services;
using RetroIO.Management.Contracts;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;

namespace RetroIO.Management.Api.Tests.Controllers;

[TestFixture]
public class X25SwitchControllerTests
{
    private string _data = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _data = Path.Combine(Path.GetTempPath(), "retroserver-x25switch-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_data);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_data))
        {
            Directory.Delete(_data, true);
        }
    }

    [Test]
    public void NoFile_GivesTheDefaults_AndTheSwitchIsNotRunning()
    {
        X25SwitchSettingsDto settings = Data(new X25SwitchController(_data).GetSettings());

        Assert.That(settings.Enabled, Is.False);
        Assert.That(settings.ConfigFile, Is.Empty);
        Assert.That(settings.BindAddress, Is.EqualTo("127.0.0.1"));
        Assert.That(settings.Running, Is.False);
        Assert.That(settings.RestartRequired, Is.False);
    }

    /// <summary>
    /// Switched on with no configuration file, the switch gets its own file in the data folder, a starter switch the
    /// switch's own reader takes. This used to be refused, which made the switch impossible to switch on from RetroAdmin
    /// (Ronny, 2026-12-25).
    /// </summary>
    [Test]
    public void SwitchingOnWithNoConfigurationFile_GivesTheSwitchItsOwnStarterFile()
    {
        X25SwitchSettingsDto saved = Data(new X25SwitchController(_data).PutSettings(
            new X25SwitchSettingsDto { Enabled = true, ConfigFile = string.Empty, BindAddress = "127.0.0.1" }));

        Assert.That(saved.ConfigFile, Is.EqualTo(X25SwitchController.DefaultConfigFile));
        string path = Path.Combine(_data, X25SwitchController.DefaultConfigFile);
        Assert.That(File.Exists(path), Is.True);
        Assert.That(RetroIO.Protocols.X25.Switch.SwitchConfigLoader.LoadFile(path).Ports, Is.Empty, "a switch with no ports yet");
    }

    [Test]
    public void SwitchingOn_KeepsAFileThatIsThere()
    {
        string path = WriteSwitchFile(new[] { "# mine", "[switch]", "name = Mine" });

        Data(new X25SwitchController(_data).PutSettings(
            new X25SwitchSettingsDto { Enabled = true, ConfigFile = "switch.conf", BindAddress = "127.0.0.1" }));

        Assert.That(File.ReadAllLines(path), Is.EqualTo(new[] { "# mine", "[switch]", "name = Mine" }));
    }

    [Test]
    public void Settings_AreSaved_AndReadBack()
    {
        X25SwitchController controller = new X25SwitchController(_data);
        Data(controller.PutSettings(new X25SwitchSettingsDto { Enabled = false, ConfigFile = "x25/switch.conf", BindAddress = "0.0.0.0" }));

        X25SwitchServerConfiguration loaded = ProtocolConfigurationLoader.ReadSettingsFile(
            _data, ProtocolConfigurationLoader.X25SwitchConfigurationFileName, X25SwitchServerConfiguration.GetDefault);
        Assert.That(loaded.ConfigFile, Is.EqualTo("x25/switch.conf"));
        Assert.That(loaded.BindAddress, Is.EqualTo("0.0.0.0"));
        Assert.That(Data(controller.GetSettings()).ConfigFile, Is.EqualTo("x25/switch.conf"));
    }

    [Test]
    public void SavingTheConfig_KeepsCommentsAndUnknownKeys_AndAddsAndRemovesSections()
    {
        string path = WriteSwitchFile(new[]
        {
            "# Ronny's test switch",
            "[switch]",
            "name = Old",
            "colour = blue",
            "[port.0]",
            "# the first line",
            "type = access",
            "transport = xot",
            "port = 2001",
            "[port.1]",
            "transport = xot",
            "port = 2002",
            "[route.0]",
            "default = yes",
            "port = 0",
            "[museum]",
            "piece = ND-100",
        });
        X25SwitchController controller = new X25SwitchController(_data);

        X25SwitchConfigDto request = Data(controller.GetConfig());
        Section(request, "switch").Values = new List<X25ConfigValueDto> { new X25ConfigValueDto { Key = "name", Value = "New" } };
        request.Sections.Remove(Section(request, "port.1"));
        request.Sections.Add(new X25ConfigSectionDto
        {
            Name = "port.2",
            Values = new List<X25ConfigValueDto>
            {
                new X25ConfigValueDto { Key = "transport", Value = "xot" },
                new X25ConfigValueDto { Key = "port", Value = "2003" },
            },
        });
        Data(controller.PutConfig(request));

        string[] lines = File.ReadAllLines(path);
        Assert.That(lines, Does.Contain("# Ronny's test switch"));
        Assert.That(lines, Does.Contain("# the first line"));
        Assert.That(lines, Does.Contain("colour = blue"), "a key the switch does not read stays");
        Assert.That(lines, Does.Contain("[museum]"), "a section the switch does not read stays");
        Assert.That(lines, Does.Contain("name = New"));
        Assert.That(lines, Does.Not.Contain("[port.1]"), "the section left out is removed");
        Assert.That(lines, Does.Contain("[port.2]"));
        Assert.That(lines, Does.Contain("port = 2003"));
    }

    [Test]
    public void AFileTheSwitchWouldRefuse_IsNotWritten_AndTheAnswerNamesTheKey()
    {
        string[] before = { "[port.0]", "type = access", "transport = xot", "port = 2001" };
        string path = WriteSwitchFile(before);
        X25SwitchController controller = new X25SwitchController(_data);

        X25SwitchConfigDto request = Data(controller.GetConfig());
        Section(request, "port.0").Values.Add(new X25ConfigValueDto { Key = "lci_base", Value = "5000" });
        string error = Error(controller.PutConfig(request));

        Assert.That(error, Does.Contain("lci_base"));
        Assert.That(File.ReadAllLines(path), Is.EqualTo(before), "the file is unchanged");
    }

    [Test]
    public void AKeyTheSwitchDoesNotRead_IsRefused()
    {
        WriteSwitchFile(new[] { "[switch]", "name = A" });
        X25SwitchController controller = new X25SwitchController(_data);

        X25SwitchConfigDto request = Data(controller.GetConfig());
        Section(request, "switch").Values.Add(new X25ConfigValueDto { Key = "colour", Value = "red" });

        Assert.That(Error(controller.PutConfig(request)), Does.Contain("colour"));
    }

    [Test]
    public void APassword_IsNeverSent_IsKeptWhenSentAsNull_AndReplacedWhenSent()
    {
        string path = WriteSwitchFile(new[] { "[user.0]", "name = ops", "password = secret1", "level = 1" });
        X25SwitchController controller = new X25SwitchController(_data);

        X25SwitchConfigDto read = Data(controller.GetConfig());
        X25ConfigValueDto password = Value(Section(read, "user.0"), "password");
        Assert.That(password.Value, Is.Null, "the password is not sent");
        Assert.That(password.SecretSet, Is.True);

        Data(controller.PutConfig(read));
        Assert.That(File.ReadAllLines(path), Does.Contain("password = secret1"), "null keeps the stored password");

        password.Value = "secret2";
        Data(controller.PutConfig(read));
        Assert.That(File.ReadAllLines(path), Does.Contain("password = secret2"));
        Assert.That(File.ReadAllLines(path), Does.Not.Contain("password = secret1"));
    }

    [Test]
    public void TheSchema_DescribesEverySectionKind()
    {
        X25ConfigSchemaDto schema = Data(new X25SwitchController(_data).GetSchema());
        List<string> kinds = new List<string>();
        for (int i = 0; i < schema.Sections.Count; i++)
        {
            kinds.Add(schema.Sections[i].Kind);
            Assert.That(schema.Sections[i].Description, Is.Not.Empty, schema.Sections[i].Kind);
        }

        Assert.That(kinds, Is.EqualTo(new[] { "switch", "network", "port", "route", "hunt", "pvc", "account", "user" }));
    }

    [Test]
    public void Restart_WhenThisServerDoesNotHostTheSwitch_SaysSo()
    {
        ActionResult<ApiResponse<X25SwitchSettingsDto>> result =
            new X25SwitchController(_data).Restart().GetAwaiter().GetResult();

        Assert.That(Error(result), Does.Contain("does not host"));
    }

    [Test]
    public void Live_ComesFromTheRunningSwitch_AndSaysWhenTheFileChangedSinceItStarted()
    {
        string path = WriteSwitchFile(new[] { "[switch]", "name = Live" });
        FakeControl control = new FakeControl
        {
            Settings = new X25SwitchServerConfiguration { Enabled = true, ConfigFile = "switch.conf", BindAddress = "127.0.0.1" },
            FileTime = File.GetLastWriteTimeUtc(path),
        };
        X25SwitchController controller = new X25SwitchController(_data, control);

        X25SwitchLiveDto live = Data(controller.GetLive(7));
        Assert.That(live.Name, Is.EqualTo("Live"));
        Assert.That(control.AskedAfter, Is.EqualTo(7));
        Assert.That(Data(controller.GetSettings()).RestartRequired, Is.False, "nothing changed since the start");

        File.SetLastWriteTimeUtc(path, control.FileTime.Value.AddSeconds(5));
        Assert.That(Data(controller.GetSettings()).RestartRequired, Is.True, "the file changed since the start");
        Assert.That(Data(controller.GetConfig()).RestartRequired, Is.True);
    }

    private string WriteSwitchFile(string[] lines)
    {
        string path = Path.Combine(_data, "switch.conf");
        File.WriteAllLines(path, lines);
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.X25SwitchConfigurationFileName,
            new X25SwitchServerConfiguration { Enabled = false, ConfigFile = "switch.conf", BindAddress = "127.0.0.1" });
        return path;
    }

    private static X25ConfigSectionDto Section(X25SwitchConfigDto config, string name)
    {
        for (int i = 0; i < config.Sections.Count; i++)
        {
            if (config.Sections[i].Name == name)
            {
                return config.Sections[i];
            }
        }

        Assert.Fail("no section " + name);
        return null!;
    }

    private static X25ConfigValueDto Value(X25ConfigSectionDto section, string key)
    {
        for (int i = 0; i < section.Values.Count; i++)
        {
            if (section.Values[i].Key == key)
            {
                return section.Values[i];
            }
        }

        Assert.Fail("no key " + key);
        return null!;
    }

    private static T Data<T>(ActionResult<ApiResponse<T>> result)
    {
        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>(), () => "refused: " + ErrorText(result));
        return ((ApiResponse<T>)((OkObjectResult)result.Result!).Value!).Data!;
    }

    private static string Error<T>(ActionResult<ApiResponse<T>> result)
    {
        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        return ErrorText(result);
    }

    private static string ErrorText<T>(ActionResult<ApiResponse<T>> result)
    {
        return result.Result is ObjectResult o && o.Value is ApiResponse<T> r ? r.Error?.Message ?? string.Empty : string.Empty;
    }

    private sealed class FakeControl : IX25SwitchControl
    {
        public X25SwitchServerConfiguration? Settings { get; set; }

        public DateTime? FileTime { get; set; }

        public long AskedAfter { get; private set; }

        public X25SwitchServerConfiguration? RunningSettings => Settings;

        public DateTime? RunningFileWriteTimeUtc => FileTime;

        public X25SwitchLiveDto GetLive(long logAfter)
        {
            AskedAfter = logAfter;
            return new X25SwitchLiveDto { Running = true, Name = "Live" };
        }
    }
}
