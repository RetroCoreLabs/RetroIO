//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Api.Services;
using RetroIO.Management.Client;
using RetroIO.Management.Contracts;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// server-settings.json is read when the server starts and applied to the log buffer, a change through
/// the API is applied at once, and the client library can read and change it.
/// </summary>
/// <remarks>
/// Until 2026-12-03 the file was written by the settings page and read by nothing (BUGS.md row
/// "SettingsController server settings").
/// </remarks>
[TestFixture]
public sealed class ServerSettingsWiringTests
{
    private string _folder = null!;

    [SetUp]
    public void SetUp()
    {
        // Never the real per-user config folder: that is the developer's own live settings.
        _folder = Path.Combine(Path.GetTempPath(), "retroio-server-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    [Test]
    public void AtStart_TheFileIsReadAndAppliedToTheLogBuffer()
    {
        ServerSettingsFile.Save(_folder, new ServerSettingsDto { AutoStart = false, LogLevel = "Warning", MaxLogEntries = 5 });

        InMemoryLogProvider logs = BuildLogBuffer(1000);

        Assert.That(logs.MaxEntries, Is.EqualTo(5), "MaxLogEntries from the file");
        Assert.That(logs.MinimumLevel, Is.EqualTo(LogLevel.Warning), "LogLevel from the file");

        ILogger logger = logs.CreateLogger("test");
        logger.LogInformation("below the level");
        for (int i = 0; i < 7; i++)
        {
            logger.LogWarning("kept {N}", i);
        }

        IReadOnlyList<LogEntryDto> entries = logs.GetLogEntries();
        Assert.That(entries.Count, Is.EqualTo(5));
        Assert.That(entries[0].Message, Is.EqualTo("kept 2"));
    }

    [Test]
    public void AtStart_WithNoFile_TheHostsCountAndTheDefaultLevelAreUsed()
    {
        InMemoryLogProvider logs = BuildLogBuffer(250);

        Assert.That(logs.MaxEntries, Is.EqualTo(250));
        Assert.That(logs.MinimumLevel, Is.EqualTo(LogLevel.Information), "the level GET reports when there is no file");
    }

    [Test]
    public void AChangeThroughTheApi_IsAppliedToTheLogBufferAtOnce()
    {
        InMemoryLogProvider logs = new InMemoryLogProvider(maxEntries: 100);
        SettingsController controller = new SettingsController(NullLogger<SettingsController>.Instance, _folder, _folder, logs);

        ActionResult<ApiResponse<ServerSettingsDto>> result = controller.UpdateServerSettings(
            new UpdateServerSettingsRequest { LogLevel = "Error", MaxLogEntries = 3 });

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        Assert.That(logs.MinimumLevel, Is.EqualTo(LogLevel.Error));
        Assert.That(logs.MaxEntries, Is.EqualTo(3));
        Assert.That(ServerSettingsFile.Load(_folder).MaxLogEntries, Is.EqualTo(3), "and it is saved for the next start");
    }

    [TestCase("Loud", null)]
    [TestCase("7", null)]
    [TestCase(null, 0)]
    public void AnUnusableValue_IsRefused_AndNothingChanges(string? level, int? count)
    {
        InMemoryLogProvider logs = new InMemoryLogProvider(maxEntries: 100);
        SettingsController controller = new SettingsController(NullLogger<SettingsController>.Instance, _folder, _folder, logs);

        ActionResult<ApiResponse<ServerSettingsDto>> result = controller.UpdateServerSettings(
            new UpdateServerSettingsRequest { LogLevel = level, MaxLogEntries = count });

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(ServerSettingsFile.Exists(_folder), Is.False, "nothing saved");
        Assert.That(logs.MaxEntries, Is.EqualTo(100));
        Assert.That(logs.MinimumLevel, Is.EqualTo(LogLevel.Trace));
    }

    [Test]
    public async Task TheClient_ReadsAndChangesTheServerSettings()
    {
        InMemoryLogProvider logs = new InMemoryLogProvider(maxEntries: 100);
        SettingsController controller = new SettingsController(NullLogger<SettingsController>.Instance, _folder, _folder, logs);
        ControllerHandler handler = new ControllerHandler(controller);
        using HttpClient http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        using ManagementApiClient client = new ManagementApiClient(http);

        ApiResponse<ServerSettingsDto>? saved = await client.UpdateServerSettingsAsync(
            new UpdateServerSettingsRequest { AutoStart = true, LogLevel = "Debug", MaxLogEntries = 42 });
        ApiResponse<ServerSettingsDto>? read = await client.GetServerSettingsAsync();

        Assert.That(handler.Calls, Is.EqualTo("PUT /api/v1/settings/server;GET /api/v1/settings/server;"));
        Assert.That(saved, Is.Not.Null);
        Assert.That(saved!.Success, Is.True);
        Assert.That(read, Is.Not.Null);
        Assert.That(read!.Data!.AutoStart, Is.True);
        Assert.That(read.Data.LogLevel, Is.EqualTo("Debug"));
        Assert.That(read.Data.MaxLogEntries, Is.EqualTo(42));
        Assert.That(logs.MaxEntries, Is.EqualTo(42), "applied in the server");
    }

    private InMemoryLogProvider BuildLogBuffer(int hostCount)
    {
        ServiceCollection services = new ServiceCollection();
        services.AddLogging(builder =>
            services.AddRetroManagementApi(builder, hostCount, enableSwagger: false, serverSettingsFolder: _folder));
        using ServiceProvider provider = services.BuildServiceProvider();
        return provider.GetRequiredService<InMemoryLogProvider>();
    }

    // Hands each request to the real controller and sends its answer back as JSON, so the client's
    // address, method and body shapes are checked against what the controller takes and returns.
    // The routes are the controller's own: [Route("api/v1/[controller]")] plus [HttpGet("server")]
    // and [HttpPut("server")].
    private sealed class ControllerHandler : HttpMessageHandler
    {
        private readonly SettingsController _controller;

        public ControllerHandler(SettingsController controller)
        {
            _controller = controller;
        }

        public string Calls { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            Calls += request.Method.Method + " " + path + ";";

            ActionResult<ApiResponse<ServerSettingsDto>> result;
            if (path == "/api/v1/settings/server" && request.Method == HttpMethod.Get)
            {
                result = _controller.GetServerSettings();
            }
            else if (path == "/api/v1/settings/server" && request.Method == HttpMethod.Put)
            {
                UpdateServerSettingsRequest? body = await request.Content!.ReadFromJsonAsync<UpdateServerSettingsRequest>(cancellationToken);
                result = _controller.UpdateServerSettings(body!);
            }
            else
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            ObjectResult answer = (ObjectResult)result.Result!;
            HttpResponseMessage response = new HttpResponseMessage((HttpStatusCode)(answer.StatusCode ?? 200));
            response.Content = JsonContent.Create(answer.Value, answer.Value!.GetType(), options: new JsonSerializerOptions(JsonSerializerDefaults.Web));
            return response;
        }
    }
}
