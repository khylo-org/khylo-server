using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Mime;
using System.Text.Json;
using System.Threading.Tasks;
using Khylo.Api.Models.StartupDtos;
using Khylo.Extensions.Json;
using Xunit;
using Xunit.v3.Priority;

namespace Khylo.Server.Integration.Tests.Controllers
{
    [TestCaseOrderer(typeof(PriorityOrderer))]
    public sealed class StartupControllerTests : IClassFixture<KhyloApplicationFactory>
    {
        private readonly KhyloApplicationFactory _factory;
        private readonly JsonSerializerOptions _jsonOptions = JsonDefaults.Options;

        public StartupControllerTests(KhyloApplicationFactory factory)
        {
            _factory = factory;
        }

        [Fact]
        [Priority(-2)]
        public async Task Configuration_EditConfig_Success()
        {
            var client = _factory.CreateClient();

            var config = new StartupConfigurationDto()
            {
                ServerName = "NewServer",
                UICulture = "NewCulture",
                MetadataCountryCode = "be",
                PreferredMetadataLanguage = "nl"
            };

            using var postResponse = await client.PostAsJsonAsync("/Startup/Configuration", config, _jsonOptions, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, postResponse.StatusCode);

            using var getResponse = await client.GetAsync("/Startup/Configuration", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
            Assert.Equal(MediaTypeNames.Application.Json, getResponse.Content.Headers.ContentType?.MediaType);

            var newConfig = await getResponse.Content.ReadFromJsonAsync<StartupConfigurationDto>(_jsonOptions, TestContext.Current.CancellationToken);
            Assert.Equal(config.ServerName, newConfig!.ServerName);
            Assert.Equal(config.UICulture, newConfig.UICulture);
            Assert.Equal(config.MetadataCountryCode, newConfig.MetadataCountryCode);
            Assert.Equal(config.PreferredMetadataLanguage, newConfig.PreferredMetadataLanguage);
        }

        [Fact]
        [Priority(-2)]
        public async Task User_DefaultUser_NameWithoutPassword()
        {
            var client = _factory.CreateClient();

            using var response = await client.GetAsync("/Startup/User", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(MediaTypeNames.Application.Json, response.Content.Headers.ContentType?.MediaType);

            var user = await response.Content.ReadFromJsonAsync<StartupUserDto>(_jsonOptions, TestContext.Current.CancellationToken);
            Assert.NotNull(user);
            Assert.NotNull(user.Name);
            Assert.NotEmpty(user.Name);
            Assert.Null(user.Password);
            Assert.False(user.HasPassword);
        }

        [Fact]
        [Priority(-2)]
        public async Task RemoteAccess_SavedChoice_ReadBack()
        {
            var client = _factory.CreateClient();

            // Going back to the remote access step shows what was saved, not the page's default
            foreach (var enabled in new[] { false, true })
            {
                using var postResponse = await client.PostAsJsonAsync("/Startup/RemoteAccess", new StartupRemoteAccessDto { EnableRemoteAccess = enabled }, _jsonOptions, TestContext.Current.CancellationToken);
                Assert.Equal(HttpStatusCode.NoContent, postResponse.StatusCode);

                using var getResponse = await client.GetAsync("/Startup/RemoteAccess", TestContext.Current.CancellationToken);
                Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
                var saved = await getResponse.Content.ReadFromJsonAsync<StartupRemoteAccessDto>(_jsonOptions, TestContext.Current.CancellationToken);
                Assert.Equal(enabled, saved!.EnableRemoteAccess);
            }
        }

        [Fact]
        [Priority(-2)]
        public async Task CompleteWizard_AdministratorHasNoPassword_BadRequest()
        {
            var client = _factory.CreateClient();

            // Setup can't be finished while the only administrator has no password: it would sign in with an empty one
            var response = await client.PostAsync("/Startup/Complete", new ByteArrayContent(Array.Empty<byte>()), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        [Fact]
        [Priority(-1)]
        public async Task User_EditUser_Success()
        {
            var client = _factory.CreateClient();

            var user = new StartupUserDto()
            {
                Name = "NewName",
                Password = "NewPassword"
            };

            var postResponse = await client.PostAsJsonAsync("/Startup/User", user, _jsonOptions, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, postResponse.StatusCode);

            var getResponse = await client.GetAsync("/Startup/User", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
            Assert.Equal(MediaTypeNames.Application.Json, getResponse.Content.Headers.ContentType?.MediaType);

            var newUser = await getResponse.Content.ReadFromJsonAsync<StartupUserDto>(_jsonOptions, TestContext.Current.CancellationToken);
            Assert.NotNull(newUser);
            Assert.Equal(user.Name, newUser.Name);
            Assert.Null(newUser.Password);

            // Going back to this step shows the account as set up (the password is never sent)
            Assert.True(newUser.HasPassword);
        }

        [Fact]
        [Priority(0)]
        public async Task CompleteWizard_Success()
        {
            var client = _factory.CreateClient();

            var response = await client.PostAsync("/Startup/Complete", new ByteArrayContent(Array.Empty<byte>()), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        [Fact]
        [Priority(1)]
        public async Task GetFirstUser_CompleteWizard_Unauthorized()
        {
            var client = _factory.CreateClient();

            using var response = await client.GetAsync("/Startup/User", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }
}
