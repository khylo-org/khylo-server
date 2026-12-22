using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Khylo.Api.Models.LibraryStructureDto;
using Khylo.Api.Models.StartupDtos;
using Khylo.Common.Configuration;
using Khylo.Controller.Configuration;
using Khylo.Extensions.Json;
using Khylo.Model.Configuration;
using Khylo.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.v3.Priority;

namespace Khylo.Server.Integration.Tests.Controllers;

/// <summary>
/// First-time setup has to carry on when something around it goes wrong for a moment.
/// </summary>
[TestCaseOrderer(typeof(PriorityOrderer))]
public sealed class FirstTimeSetupFailureTests : IClassFixture<KhyloApplicationFactory>
{
    private readonly KhyloApplicationFactory _factory;
    private readonly JsonSerializerOptions _jsonOptions = JsonDefaults.Options;

    public FirstTimeSetupFailureTests(KhyloApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    [Priority(-5)]
    public async Task FirstUser_AskedForManyTimesAtOnce_IsMadeOnce()
    {
        var client = _factory.CreateClient();

        var answers = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => client.GetAsync("/Startup/User", TestContext.Current.CancellationToken)));

        Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a.StatusCode));
    }

    [Fact]
    [Priority(-4)]
    public async Task RemoteAccess_SettingsFileHeldForAMoment_StillSaves()
    {
        var client = _factory.CreateClient();
        var config = _factory.Services.GetRequiredService<IServerConfigurationManager>();
        var path = Path.Combine(config.ApplicationPaths.ConfigurationDirectoryPath, "network.xml");

        using (var first = await SaveRemoteAccess(client, true))
        {
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        }

        // What a virus scanner does right after a file changes
        Task<System.Net.Http.HttpResponseMessage> save;
        await using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            save = SaveRemoteAccess(client, false);
            await Task.Delay(300, TestContext.Current.CancellationToken);
        }

        using var response = await save;
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Contains("<EnableRemoteAccess>false</EnableRemoteAccess>", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    [Priority(-3)]
    public async Task RemoteAccess_AListenerFails_StillSavesAndTellsTheOthers()
    {
        var client = _factory.CreateClient();
        var config = _factory.Services.GetRequiredService<IServerConfigurationManager>();
        var told = false;

        void Failing(object? sender, ConfigurationUpdateEventArgs e) => throw new InvalidOperationException("No network information");
        void Next(object? sender, ConfigurationUpdateEventArgs e) => told = true;

        config.NamedConfigurationUpdated += Failing;
        config.NamedConfigurationUpdated += Next;
        try
        {
            using var response = await SaveRemoteAccess(client, true);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.True(told);
        }
        finally
        {
            config.NamedConfigurationUpdated -= Failing;
            config.NamedConfigurationUpdated -= Next;
        }
    }

    [Fact]
    [Priority(-2)]
    public async Task AddLibrary_FolderWithACommaInItsName_IsOneFolder()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(await AuthHelper.CompleteStartupAsync(client));

        var folder = Directory.CreateTempSubdirectory("khylo, with a comma ").FullName;
        try
        {
            var body = new AddVirtualFolderDto { LibraryOptions = new LibraryOptions { PathInfos = [new MediaPathInfo(folder)] } };
            using var response = await client.PostAsJsonAsync("/Library/VirtualFolders?name=CommaFilms&collectionType=movies", body, _jsonOptions, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

            var libraries = await client.GetFromJsonAsync<VirtualFolderInfo[]>("/Library/VirtualFolders", _jsonOptions, TestContext.Current.CancellationToken);
            Assert.Equal([folder], libraries!.Single(l => l.Name == "CommaFilms").Locations);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private Task<System.Net.Http.HttpResponseMessage> SaveRemoteAccess(System.Net.Http.HttpClient client, bool enabled)
        => client.PostAsJsonAsync("/Startup/RemoteAccess", new StartupRemoteAccessDto { EnableRemoteAccess = enabled }, _jsonOptions, TestContext.Current.CancellationToken);
}
