using System;
using System.IO;
using Khylo.Api.Helpers;
using Khylo.Data;
using Khylo.Database.Implementations.Entities;
using Khylo.Database.Implementations.Enums;
using Khylo.Server.Implementations.Users;
using Xunit;

namespace Khylo.Api.Tests.Helpers;

public sealed class HouseholdHeadTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "khylo-head-tests-" + Guid.NewGuid().ToString("N"));
    private readonly HomeProfileStore _store;

    public HouseholdHeadTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new HomeProfileStore(_dir);
    }

    [Fact]
    public void TheHomesOwner_IsTheHead()
    {
        var owner = NewUser("Owner");
        _store.AddProfile(owner.Id, NewUser("Partner").Id);

        Assert.True(HouseholdHead.Is(owner, _store));
    }

    [Fact]
    public void AGrownUpProfileInTheHome_IsNot()
    {
        var owner = NewUser("Owner");
        var partner = NewUser("Partner");
        _store.AddProfile(owner.Id, partner.Id);

        Assert.False(HouseholdHead.Is(partner, _store));
        Assert.True(HouseholdHead.MayAddDevices(partner, _store));
    }

    [Fact]
    public void AKidsProfile_IsNot()
    {
        var owner = NewUser("Owner");
        var kid = NewUser("Kid");
        _store.AddProfile(owner.Id, kid.Id);
        _store.MarkKids(kid.Id);

        Assert.False(HouseholdHead.Is(kid, _store));
        Assert.False(HouseholdHead.MayAddDevices(kid, _store));
    }

    [Fact]
    public void SomeoneSharedWithOutsideTheHome_IsTheHeadOfTheirOwn()
    {
        Assert.True(HouseholdHead.Is(NewUser("Friend"), _store));
    }

    [Fact]
    public void AnAccountThatOnlyManagesTheServer_CanStillSignOut()
    {
        // A TV signed in as the admin account must never be left without Sign out
        var admin = NewUser("Admin");
        admin.SetPermission(PermissionKind.IsAdministrator, true);
        admin.SetPermission(PermissionKind.EnableMediaPlayback, false);

        Assert.True(HouseholdHead.Is(admin, _store));
    }

    [Fact]
    public void AnAdministratorWhoIsAProfileInSomeoneElsesHome_CanStillSignOut()
    {
        var owner = NewUser("Owner");
        var admin = NewUser("Admin");
        admin.SetPermission(PermissionKind.IsAdministrator, true);
        _store.AddProfile(owner.Id, admin.Id);

        Assert.True(HouseholdHead.Is(admin, _store));
    }

    [Fact]
    public void NoUser_IsNot()
    {
        Assert.False(HouseholdHead.Is(null, _store));
        Assert.False(HouseholdHead.MayAddDevices(null, _store));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private static User NewUser(string name)
    {
        var user = new User(name, typeof(DefaultAuthenticationProvider).FullName!, typeof(DefaultPasswordResetProvider).FullName!) { Id = Guid.NewGuid() };
        user.AddDefaultPermissions();
        return user;
    }
}
