using System.Net;
using System.Threading.Tasks;
using Khylo.Api.Models.HomeProfileDtos;
using Khylo.Api.Models.UserDtos;
using Khylo.Model.Dto;
using Xunit;

namespace Khylo.Server.Integration.Tests.Controllers;

/// <summary>
/// On a server that is already set up: a new administrator takes over, and the old account becomes an ordinary one.
/// </summary>
public sealed class SeparateAdminTests : IClassFixture<KhyloApplicationFactory>
{
    private const string Password = SeparateAdminHelpers.Password;
    private const string Path = "Khylo/HomeProfiles/Admin/SeparateAdmin";

    private readonly KhyloApplicationFactory _factory;

    public SeparateAdminTests(KhyloApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SeparateAdmin_HandsTheServerOverAndKeepsTheOldAccountsHome()
    {
        var original = _factory.CreateClient();
        original.DefaultRequestHeaders.AddAuthHeader(await AuthHelper.CompleteStartupAsync(original));
        var me = await SeparateAdminHelpers.GetAsync<UserDto>(original, "Users/Me");
        const string StartupPassword = "Integration-Test-Passw0rd!";
        var tv = await SeparateAdminHelpers.SignInAsync(_factory, me.Name, StartupPassword, "living-room-tv");
        var partner = await SeparateAdminHelpers.PostForAsync<HomeProfileDto>(original, "Khylo/HomeProfiles", new CreateHomeProfileRequest { Name = "partner" });

        Assert.Equal(HttpStatusCode.OK, await SeparateAdminHelpers.PostAsync(original, "Users/New", new CreateUserByName { Name = "visitor", Password = Password }));
        var visitor = await SeparateAdminHelpers.SignInAsync(_factory, "visitor", Password, "visitor-web");

        NewAccountRequest Request(string name, string password, string current) => new() { Name = name, Password = password, CurrentPassword = current };
        Assert.Equal(HttpStatusCode.Forbidden, await SeparateAdminHelpers.PostAsync(visitor, Path, Request("manager", Password, Password)));
        Assert.Equal(HttpStatusCode.Forbidden, await SeparateAdminHelpers.PostAsync(original, Path, Request("manager", Password, "not-the-password")));
        Assert.Equal(HttpStatusCode.BadRequest, await SeparateAdminHelpers.PostAsync(original, Path, Request("visitor", Password, StartupPassword)));
        Assert.Equal(HttpStatusCode.BadRequest, await SeparateAdminHelpers.PostAsync(original, Path, Request("manager", "password123", StartupPassword)));
        Assert.DoesNotContain(await SeparateAdminHelpers.GetAsync<UserDto[]>(original, "Users"), u => u.Name == "manager");

        var created = await SeparateAdminHelpers.PostForAsync<HomeProfileDto>(original, Path, Request("manager", Password, StartupPassword));

        var manager = await SeparateAdminHelpers.SignInAsync(_factory, "manager", Password, "manager-web");
        var managerUser = await SeparateAdminHelpers.GetAsync<UserDto>(manager, "Users/Me");
        Assert.Equal(created.Id, managerUser.Id);
        Assert.True(managerUser.Policy.IsAdministrator);
        Assert.True(managerUser.Policy.IsHidden);
        Assert.False(managerUser.Policy.EnableMediaPlayback);

        // A TV that was already signed in stays signed in, as an ordinary account, and loses the admin pages at once
        var onTv = await SeparateAdminHelpers.GetAsync<UserDto>(tv, "Users/Me");
        Assert.Equal(me.Id, onTv.Id);
        Assert.False(onTv.Policy.IsAdministrator);
        Assert.False(onTv.Policy.EnableContentDeletion);
        Assert.False(onTv.Policy.EnableRemoteControlOfOtherUsers);
        Assert.True(onTv.Policy.EnableMediaPlayback);
        Assert.True(onTv.Policy.EnableLiveTvManagement);
        using (var adminPage = await tv.GetAsync("Khylo/HomeProfiles/Admin", TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.Forbidden, adminPage.StatusCode);
        }

        var home = await SeparateAdminHelpers.GetAsync<HomeProfilesDto>(tv, "Khylo/HomeProfiles");
        Assert.True(home.CanManage);
        Assert.Contains(home.Profiles, p => p.Id.Equals(partner.Id));
        Assert.DoesNotContain(home.Profiles, p => p.Id.Equals(managerUser.Id));

        Assert.Equal(HttpStatusCode.Forbidden, await SeparateAdminHelpers.PostAsync(tv, Path, Request("second", Password, StartupPassword)));
        Assert.Equal(HttpStatusCode.BadRequest, await SeparateAdminHelpers.PostAsync(manager, Path, Request("second", Password, Password)));
    }
}
