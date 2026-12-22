using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Khylo.Api.Models.HomeProfileDtos;
using Khylo.Api.Models.StartupDtos;
using Khylo.Api.Models.UserDtos;
using Khylo.Extensions.Json;
using Khylo.Model.Dto;
using Khylo.Model.QuickConnect;
using Xunit;

namespace Khylo.Server.Integration.Tests.Controllers;

/// <summary>
/// During setup: the administrator only manages the server, and a second account is made for watching.
/// </summary>
public sealed class WatchAccountSetupTests : IClassFixture<KhyloApplicationFactory>
{
    private const string Password = SeparateAdminHelpers.Password;

    private readonly KhyloApplicationFactory _factory;

    public WatchAccountSetupTests(KhyloApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SetupWithASeparateAdmin_KeepsItOutOfTheHome()
    {
        // As setup does it: the administrator gets a password, then signs in before setup is finished
        var anonymous = _factory.CreateClient();
        var first = await SeparateAdminHelpers.GetAsync<StartupUserDto>(anonymous, "Startup/User");
        var adminName = first.Name!;
        Assert.Equal(HttpStatusCode.NoContent, await SeparateAdminHelpers.PostAsync(anonymous, "Startup/User", new StartupUserDto { Name = adminName, Password = Password }));
        var admin = await SeparateAdminHelpers.SignInAsync(_factory, adminName, Password, "setup-admin");

        // A profile added before the choice was made
        var early = await SeparateAdminHelpers.PostForAsync<HomeProfileDto>(admin, "Khylo/HomeProfiles", new CreateHomeProfileRequest { Name = "early" });

        const string WatchPath = "Khylo/HomeProfiles/Admin/WatchAccount";
        Assert.Equal(HttpStatusCode.BadRequest, await SeparateAdminHelpers.PostAsync(admin, WatchPath, new NewAccountRequest { Name = adminName, Password = Password }));
        Assert.Equal(HttpStatusCode.BadRequest, await SeparateAdminHelpers.PostAsync(admin, WatchPath, new NewAccountRequest { Name = "watcher", Password = "short" }));
        var watcherAccount = await SeparateAdminHelpers.PostForAsync<HomeProfileDto>(admin, WatchPath, new NewAccountRequest { Name = "watcher", Password = Password });

        Assert.Equal(HttpStatusCode.NoContent, await SeparateAdminHelpers.PostAsync(admin, "Startup/Complete", new { }));

        var adminUser = await SeparateAdminHelpers.GetAsync<UserDto>(admin, "Users/Me");
        Assert.True(adminUser.Policy.IsAdministrator);
        Assert.True(adminUser.Policy.IsHidden);
        Assert.False(adminUser.Policy.EnableMediaPlayback);
        Assert.Equal(HttpStatusCode.BadRequest, await SeparateAdminHelpers.PostAsync(admin, WatchPath, new NewAccountRequest { Name = "again", Password = Password }));

        var watcher = await SeparateAdminHelpers.SignInAsync(_factory, "watcher", Password, "watcher-web");
        var watcherUser = await SeparateAdminHelpers.GetAsync<UserDto>(watcher, "Users/Me");
        Assert.False(watcherUser.Policy.IsAdministrator);
        Assert.True(watcherUser.Policy.EnableMediaPlayback);
        Assert.True(watcherUser.Policy.EnableLiveTvManagement);
        Assert.False(watcherUser.Policy.EnableContentDeletion);

        // The home belongs to the watching account now, with the earlier profile, and without the administrator
        var home = await SeparateAdminHelpers.GetAsync<HomeProfilesDto>(watcher, "Khylo/HomeProfiles");
        Assert.True(home.CanManage);
        Assert.Contains(home.Profiles, p => p.Id.Equals(early.Id));
        Assert.DoesNotContain(home.Profiles, p => p.Id.Equals(adminUser.Id));
        Assert.Equal(HttpStatusCode.Forbidden, await SeparateAdminHelpers.PostAsync(watcher, $"Khylo/HomeProfiles/{adminUser.Id}/Switch", new { Pin = "1234" }));

        // The administrator has no home and can't start one
        var adminHome = await SeparateAdminHelpers.GetAsync<HomeProfilesDto>(admin, "Khylo/HomeProfiles");
        Assert.False(adminHome.CanManage);
        Assert.Single(adminHome.Profiles);
        Assert.Equal(HttpStatusCode.Forbidden, await SeparateAdminHelpers.PostAsync(admin, "Khylo/HomeProfiles", new CreateHomeProfileRequest { Name = "under-admin" }));

        await SignTvInAsWatcherAsync(admin, watcherAccount.Id);
        await KidsLimitsStayInsideTheOwnersAsync(admin, watcher, watcherAccount.Id, early.Id);
    }

    // The setup step that signs a TV in: the administrator approves its code for the watching account
    private async Task SignTvInAsWatcherAsync(HttpClient admin, Guid watcherId)
    {
        const string TvHeader = "MediaBrowser Client=\"Khylo%20TV%20test\", DeviceId=\"tv-1\", Device=\"TV\", Version=\"1.0\"";
        var tv = _factory.CreateClient();
        tv.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, TvHeader);
        using var initiated = await tv.PostAsync("QuickConnect/Initiate", null, TestContext.Current.CancellationToken);
        initiated.EnsureSuccessStatusCode();
        var code = (await initiated.Content.ReadFromJsonAsync<QuickConnectResult>(JsonDefaults.Options, TestContext.Current.CancellationToken))!;

        using var approved = await admin.PostAsync($"QuickConnect/Authorize?code={code.Code}&userId={watcherId}", null, TestContext.Current.CancellationToken);
        approved.EnsureSuccessStatusCode();

        using var signedIn = await tv.PostAsJsonAsync("Users/AuthenticateWithQuickConnect", new { code.Secret }, JsonDefaults.Options, TestContext.Current.CancellationToken);
        signedIn.EnsureSuccessStatusCode();
        var token = await SeparateAdminHelpers.ReadTokenAsync(signedIn);
        tv.DefaultRequestHeaders.Remove(AuthHelper.AuthHeaderName);
        tv.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, TvHeader + ", Token=" + token);

        var user = await SeparateAdminHelpers.GetAsync<UserDto>(tv, "Users/Me");
        Assert.Equal(watcherId, user.Id);
        Assert.False(user.Policy.IsAdministrator);
    }

    private async Task KidsLimitsStayInsideTheOwnersAsync(HttpClient admin, HttpClient watcher, Guid watcherId, Guid memberId)
    {
        var options = await SeparateAdminHelpers.GetAsync<KidsOptionsDto>(watcher, "Khylo/HomeProfiles/KidsOptions");
        var young = options.Levels[0].Score;
        var older = options.Levels[^1].Score;
        Assert.True(older > young);

        var kid = await SeparateAdminHelpers.PostForAsync<HomeProfileDto>(
            watcher,
            "Khylo/HomeProfiles",
            new CreateHomeProfileRequest { Name = "kid", IsKids = true, MaxParentalRating = young, OwnerPin = "4821" });
        var path = $"Khylo/HomeProfiles/{kid.Id}/KidsLimits";
        var library = Guid.NewGuid();
        var wanted = new KidsLimitsDto { MaxParentalRating = older, AllowUnrated = true, AllowLiveTv = false, Libraries = [library] };

        // The home's owner can change them
        Assert.Contains((await SeparateAdminHelpers.GetAsync<HomeProfilesDto>(watcher, "Khylo/HomeProfiles")).Profiles, p => p.Id.Equals(kid.Id) && p.CanEditLimits);
        Assert.Equal(young, (await SeparateAdminHelpers.GetAsync<KidsLimitsDto>(watcher, path)).MaxParentalRating);
        Assert.Equal(HttpStatusCode.NoContent, await SeparateAdminHelpers.PostAsync(watcher, path, wanted));
        var saved = await SeparateAdminHelpers.GetAsync<KidsLimitsDto>(watcher, path);
        Assert.Equal(older, saved.MaxParentalRating);
        Assert.True(saved.AllowUnrated);
        Assert.False(saved.AllowLiveTv);
        Assert.Equal(library, Assert.Single(saved.Libraries));
        Assert.Equal(HttpStatusCode.BadRequest, await SeparateAdminHelpers.PostAsync(watcher, path, new KidsLimitsDto { MaxParentalRating = young }));

        // Not the child, not another profile in the home, not another household, not the managing administrator
        using var switched = await watcher.PostAsJsonAsync($"Khylo/HomeProfiles/{kid.Id}/Switch", new { }, JsonDefaults.Options, TestContext.Current.CancellationToken);
        switched.EnsureSuccessStatusCode();
        var child = _factory.CreateClient();
        child.DefaultRequestHeaders.AddAuthHeader(await SeparateAdminHelpers.ReadTokenAsync(switched));
        Assert.Equal(HttpStatusCode.Forbidden, await SeparateAdminHelpers.PostAsync(child, path, wanted));

        var owner = await SeparateAdminHelpers.SignInAsync(_factory, "watcher", Password, "watcher-again");
        using var toMember = await owner.PostAsJsonAsync($"Khylo/HomeProfiles/{memberId}/Switch", new { }, JsonDefaults.Options, TestContext.Current.CancellationToken);
        toMember.EnsureSuccessStatusCode();
        var member = _factory.CreateClient();
        member.DefaultRequestHeaders.AddAuthHeader(await SeparateAdminHelpers.ReadTokenAsync(toMember));
        Assert.Equal(HttpStatusCode.Forbidden, await SeparateAdminHelpers.PostAsync(member, path, wanted));

        Assert.Equal(HttpStatusCode.OK, await SeparateAdminHelpers.PostAsync(admin, "Users/New", new CreateUserByName { Name = "neighbour", Password = Password }));
        var neighbour = await SeparateAdminHelpers.SignInAsync(_factory, "neighbour", Password, "neighbour-web");
        Assert.Equal(HttpStatusCode.Forbidden, await SeparateAdminHelpers.PostAsync(neighbour, path, wanted));
        Assert.Equal(HttpStatusCode.Forbidden, await SeparateAdminHelpers.PostAsync(admin, path, wanted));

        // An owner who is limited themselves can't give a child more than they have
        var again = await SeparateAdminHelpers.SignInAsync(_factory, "watcher", Password, "watcher-limited");
        var ownerPolicy = (await SeparateAdminHelpers.GetAsync<UserDto>(again, "Users/Me")).Policy;
        ownerPolicy.MaxParentalRating = young;
        Assert.Equal(HttpStatusCode.NoContent, await SeparateAdminHelpers.PostAsync(admin, $"Users/{watcherId}/Policy", ownerPolicy));
        Assert.Equal(HttpStatusCode.NoContent, await SeparateAdminHelpers.PostAsync(again, path, wanted));
        Assert.Equal(young, (await SeparateAdminHelpers.GetAsync<KidsLimitsDto>(again, path)).MaxParentalRating);
    }
}
