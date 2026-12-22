using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Khylo.Api.Models.UserDtos;
using Khylo.Extensions.Json;
using Xunit;

namespace Khylo.Server.Integration.Tests.Controllers;

/// <summary>
/// "Forgot password" approved by an administrator, who types the code the person reads out; an unknown name gets a code nobody
/// can approve.
/// </summary>
public sealed class PasswordResetByAdministratorTests : IClassFixture<KhyloApplicationFactory>
{
    private const string Password = SeparateAdminHelpers.Password;
    private const string NewPassword = "a-brand-new-long-password";

    private readonly KhyloApplicationFactory _factory;

    public PasswordResetByAdministratorTests(KhyloApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ForgotPassword_AnAdministratorApprovesByTheCode_AndAnUnknownNameCanNeverBeApproved()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var admin = _factory.CreateClient();
        admin.DefaultRequestHeaders.AddAuthHeader(await AuthHelper.CompleteStartupAsync(admin));
        Assert.Equal(HttpStatusCode.OK, await SeparateAdminHelpers.PostAsync(admin, "Users/New", new CreateUserByName { Name = "grandpa", Password = Password }));

        var page = _factory.CreateClient();
        page.DefaultRequestHeaders.TryAddWithoutValidation(AuthHelper.AuthHeaderName, AuthHelper.DummyAuthHeader);

        // A name that doesn't exist gets a code that looks the same, but nobody can approve it and nobody is told
        var nobody = await PasswordResetTests.StartAsync(page, "nobody-by-this-name");
        Assert.Matches("^[A-Z0-9]{6}$", nobody.Code);
        Assert.Equal(HttpStatusCode.NotFound, await SeparateAdminHelpers.PostAsync(admin, "Khylo/PasswordReset/Approve", new { Code = nobody.Code }));
        Assert.DoesNotContain("nobody-by-this-name", await admin.GetStringAsync("Khylo/PasswordReset/Requests", cancellationToken), StringComparison.Ordinal);

        var start = await PasswordResetTests.StartAsync(page, "grandpa");
        using (var approved = await admin.PostAsJsonAsync("Khylo/PasswordReset/Approve", new { Code = start.Code }, JsonDefaults.Options, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
            Assert.Contains("grandpa", await approved.Content.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.OK, await SeparateAdminHelpers.PostAsync(page, $"Khylo/PasswordReset/{start.Secret}/Complete", new { NewPassword }));
        await SeparateAdminHelpers.SignInAsync(_factory, "grandpa", NewPassword, "grandpas-tablet");
    }
}
