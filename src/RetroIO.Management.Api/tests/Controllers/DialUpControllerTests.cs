//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Contracts;
using RetroIO.Server;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// The dial-up settings page reads and writes the file the server itself loads at start.
/// </summary>
/// <remarks>
/// Not run in parallel: the data folder is chosen by the RETROFS_DATA_PATH environment variable, which is the same for
/// the whole test process.
/// </remarks>
[TestFixture]
[NonParallelizable]
public class DialUpControllerTests
{
    private string _data = string.Empty;
    private string? _oldDataPath;

    [SetUp]
    public void SetUp()
    {
        _data = Path.Combine(Path.GetTempPath(), "retroserver-dialup-test-" + Guid.NewGuid().ToString("N"));
        _oldDataPath = Environment.GetEnvironmentVariable("RETROFS_DATA_PATH");
        Environment.SetEnvironmentVariable("RETROFS_DATA_PATH", _data);
    }

    [TearDown]
    public void TearDown()
    {
        Environment.SetEnvironmentVariable("RETROFS_DATA_PATH", _oldDataPath);
        if (Directory.Exists(_data))
        {
            Directory.Delete(_data, true);
        }
    }

    /// <summary>
    /// With no file yet, the settings are the defaults the server itself starts with.
    /// </summary>
    [Test]
    public void NoFile_GivesTheDefaults_AndWritesNothing()
    {
        DialUpSettingsDto settings = Data(new DialUpController(_data).GetSettings());
        AssertSameKeys(new DialUpServerConfiguration(), settings);
        Assert.That(File.Exists(SettingsFile()), Is.False);
    }

    /// <summary>
    /// Every key of the settings class, each with a value other than its default, comes back as sent and is in the file
    /// the server's loader reads. A key added to the class and forgotten here or in the controller fails by name.
    /// </summary>
    [Test]
    public void EveryKey_Saved_IsReadBack_AndIsWhatTheServerLoads()
    {
        DialUpController controller = new DialUpController(_data);
        DialUpSettingsDto sent = NotDefault();
        Assert.That(controller.PutSettings(sent).Result, Is.InstanceOf<OkObjectResult>());

        DialUpServerConfiguration loaded = ProtocolConfigurationLoader.LoadDialUpConfiguration(
            _data, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        AssertSameKeys(loaded, sent);
        AssertSameKeys(loaded, Data(controller.GetSettings()));

        DialUpServerConfiguration defaults = new DialUpServerConfiguration();
        PropertyInfo[] keys = typeof(DialUpServerConfiguration).GetProperties(BindingFlags.Public | BindingFlags.Instance);
        for (int i = 0; i < keys.Length; i++)
        {
            Assert.That(keys[i].GetValue(loaded), Is.Not.EqualTo(keys[i].GetValue(defaults)), keys[i].Name + " was not saved");
        }
    }

    /// <summary>
    /// The next start of the server uses the saved values: RetroServer's own composition, given no other settings,
    /// switches the service on with them. The controller is made as DI makes it, so it picks the folder itself.
    /// </summary>
    [Test]
    public void SavedSettings_AreUsedAtTheNextStart()
    {
        DialUpSettingsDto sent = NotDefault();
        Assert.That(new DialUpController().PutSettings(sent).Result, Is.InstanceOf<OkObjectResult>());

        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddRetroServer(builder.Configuration, builder.Logging, new RetroServerOptions
        {
            EnableTnfs = false,
            EnableEconet = false,
            EnableDriveWire = false,
            EnableXmsgHub = false,
            EnableXmsgNode = false,
            EnableManagementApi = false,
            EnableSwagger = false,
            PrintBanners = false,
        });

        DialUpServerConfiguration? started = null;
        for (int i = 0; i < builder.Services.Count; i++)
        {
            if (builder.Services[i].ServiceType == typeof(DialUpServerConfiguration))
            {
                started = (DialUpServerConfiguration?)builder.Services[i].ImplementationInstance;
            }
        }

        Assert.That(started, Is.Not.Null, "the dial-up service is not switched on at start");
        AssertSameKeys(started!, sent);
    }

    /// <summary>
    /// A value the service could not start with is refused, and nothing is written.
    /// </summary>
    /// <param name="key">
    /// The setting.
    /// </param>
    /// <param name="value">
    /// The bad value.
    /// </param>
    [TestCase("Port", 0)]
    [TestCase("Port", 65536)]
    [TestCase("BindAddress", "")]
    [TestCase("BindAddress", "not-an-address")]
    [TestCase("MaxCalls", 0)]
    [TestCase("Network", "")]
    [TestCase("Network", "10.42")]
    [TestCase("Network", "10.42.0.256")]
    [TestCase("PrefixLength", 7)]
    [TestCase("PrefixLength", 28)]
    public void BadValue_IsRefused_AndNothingIsWritten(string key, object value)
    {
        DialUpSettingsDto settings = NotDefault();
        typeof(DialUpSettingsDto).GetProperty(key)!.SetValue(settings, value);

        Assert.That(new DialUpController(_data).PutSettings(settings).Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(File.Exists(SettingsFile()), Is.False);
    }

    /// <summary>
    /// The smallest network the API takes is one the server really starts with; the next smaller is not.
    /// </summary>
    /// <param name="prefixLength">
    /// The prefix length.
    /// </param>
    /// <param name="starts">
    /// Whether the server starts.
    /// </param>
    [TestCase(27, true)]
    [TestCase(28, false)]
    public void TheLimitOfThePrefixLength_IsTheServersOwn(int prefixLength, bool starts)
    {
        DialUpServerConfiguration config = new DialUpServerConfiguration { Port = 0, PrefixLength = prefixLength };
        using RetroIO.Server.DialUp.DialUpServer server = new RetroIO.Server.DialUp.DialUpServer(config, Moq.Mock.Of<RetroIO.Identity.IRetroIDP>());
        if (starts)
        {
            Assert.DoesNotThrow(server.Start);
        }
        else
        {
            Assert.That(server.Start, Throws.InstanceOf<System.ArgumentOutOfRangeException>());
        }
    }

    /// <summary>
    /// The calls carry no exception from the administrator rule every management call falls under.
    /// </summary>
    [Test]
    public void TheCalls_AreForAdministrators_LikeTheDriveWireCalls()
    {
        Assert.That(typeof(DialUpController).GetCustomAttributes(typeof(IAllowAnonymous), true), Is.Empty);
        Assert.That(typeof(DialUpController).GetMethod(nameof(DialUpController.GetSettings))!.GetCustomAttributes(typeof(IAllowAnonymous), true), Is.Empty);
        Assert.That(typeof(DialUpController).GetMethod(nameof(DialUpController.PutSettings))!.GetCustomAttributes(typeof(IAllowAnonymous), true), Is.Empty);
    }

    /// <summary>
    /// Enabled comes first, and every field says in words what it is.
    /// </summary>
    [Test]
    public void EveryField_HasADescription_AndEnabledIsFirst()
    {
        PropertyInfo[] fields = typeof(DialUpSettingsDto).GetProperties(BindingFlags.Public | BindingFlags.Instance);
        Assert.That(fields[0].Name, Is.EqualTo("Enabled"));
        for (int i = 0; i < fields.Length; i++)
        {
            Assert.That(fields[i].GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description, Is.Not.Null.And.Not.Empty, fields[i].Name);
        }
    }

    private static DialUpSettingsDto NotDefault()
    {
        return new DialUpSettingsDto
        {
            Enabled = true,
            Port = 6500,
            BindAddress = "0.0.0.0",
            MaxCalls = 5,
            Network = "10.50.0.0",
            PrefixLength = 20,
            Greeting = "Welcome",
        };
    }

    // Compares by the settings class's own properties, so a new key cannot be forgotten.
    private static void AssertSameKeys(DialUpServerConfiguration config, DialUpSettingsDto dto)
    {
        PropertyInfo[] keys = typeof(DialUpServerConfiguration).GetProperties(BindingFlags.Public | BindingFlags.Instance);
        Assert.That(keys, Is.Not.Empty);
        for (int i = 0; i < keys.Length; i++)
        {
            PropertyInfo? field = typeof(DialUpSettingsDto).GetProperty(keys[i].Name);
            Assert.That(field, Is.Not.Null, keys[i].Name + " has no field in the API");
            Assert.That(field!.GetValue(dto), Is.EqualTo(keys[i].GetValue(config)), keys[i].Name);
        }
    }

    private string SettingsFile()
    {
        return Path.Combine(_data, ProtocolConfigurationLoader.DialUpConfigurationFileName);
    }

    private static T Data<T>(ActionResult<ApiResponse<T>> result)
    {
        return ((ApiResponse<T>)((OkObjectResult)result.Result!).Value!).Data!;
    }
}
