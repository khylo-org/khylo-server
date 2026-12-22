using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Khylo.Api.Models.UserDtos;
using Khylo.Extensions.Json;
using Xunit;

namespace Khylo.Server.Integration.Tests.Controllers;

/// <summary>
/// "Forgot password" by approval, over HTTP: ask on the sign-in page, approve on a signed-in device or by an administrator,
/// choose a new password, sign in with it.
/// </summary>
public sealed class PasswordResetTests : IClassFixture<KhyloApplicationFactory>
{
    private const string Password = SeparateAdminHelpers.Password;
    private const string NewPassword = "a-brand-new-long-password";

    private readonly KhyloApplicationFactory _factory;

    public PasswordResetTests(KhyloApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ForgotPassword_ApprovedOnTheirOwnTv_SetsANewPasswordTheyCanSignInWith()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var admin = _factory.CreateClient();
        admin.DefaultRequestHeaders.AddAuthHeader(await AuthHelper.CompleteStartupAsync(admin));
        Assert.Equal(HttpStatusCode.OK, await SeparateAdminHelpers.PostAsync(admin, "Users/New", new CreateUserByName { Name = "mom", Password = Password }));
        Assert.Equal(HttpStatusCode.OK, await SeparateAdminHelpers.PostAsync(admin, "Users/New", new CreateUserByName { Name = "visitor", Password = Password }));
        var momsTv = await SeparateAdminHelpers.SignInAsync(_factory, "mom", Password, "living-room-tv");
        var visitor = await SeparateAdminHelpers.SignInAsync(_factory, "visitor", Password, "visitor-phone");

        // The sign-in page, not signed in
        var page = _factory.CreateClient();
        page.DefaultRequestHeaders.TryAddWithoutValidation(AuthHelper.AuthHeaderName, AuthHelper.DummyAuthHeader);
        var start = await StartAsync(page, "mom");
        Assert.Equal("Waiting", await StageAsync(page, start.Secret));

        // Someone else can't approve it, and the administrators' list never carries the code
        Assert.Equal(HttpStatusCode.NotFound, await SeparateAdminHelpers.PostAsync(visitor, "Khylo/PasswordReset/Approve", new { Code = start.Code }));
        var list = await admin.GetStringAsync("Khylo/PasswordReset/Requests", cancellationToken);
        Assert.Contains("\"mom\"", list, StringComparison.Ordinal);
        Assert.DoesNotContain(start.Code, list, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.GetAsync("Khylo/PasswordReset/Requests", cancellationToken)).StatusCode);

        // Mom's TV types the code where it approves Quick Connect codes
        using (var approved = await momsTv.PostAsync($"QuickConnect/Authorize?code={start.Code}", null, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        }

        Assert.Equal("Approved", await StageAsync(page, start.Secret));

        // The rules still apply; a password they turn down doesn't use the approval up
        Assert.Equal(HttpStatusCode.BadRequest, await SeparateAdminHelpers.PostAsync(page, $"Khylo/PasswordReset/{start.Secret}/Complete", new { NewPassword = "short" }));
        using (var done = await page.PostAsJsonAsync($"Khylo/PasswordReset/{start.Secret}/Complete", new { NewPassword }, JsonDefaults.Options, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, await SeparateAdminHelpers.PostAsync(page, $"Khylo/PasswordReset/{start.Secret}/Complete", new { NewPassword = NewPassword + "2" }));

        // The new password works, the old one doesn't, and the TV that approved is still signed in
        await SeparateAdminHelpers.SignInAsync(_factory, "mom", NewPassword, "new-laptop");
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync("mom", Password));
        Assert.Equal(HttpStatusCode.OK, (await momsTv.GetAsync("Users/Me", cancellationToken)).StatusCode);
    }

    internal static async Task<Started> StartAsync(HttpClient page, string name)
    {
        using var response = await page.PostAsJsonAsync("Khylo/PasswordReset", new { UserName = name }, JsonDefaults.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return new Started(body.RootElement.GetProperty("Code").GetString()!, body.RootElement.GetProperty("Secret").GetString()!);
    }

    internal static async Task<string> StageAsync(HttpClient page, string secret)
    {
        using var body = JsonDocument.Parse(await page.GetStringAsync($"Khylo/PasswordReset/{secret}", TestContext.Current.CancellationToken));
        return body.RootElement.GetProperty("Stage").GetString()!;
    }

    private async Task<HttpStatusCode> SignInStatusAsync(string name, string password)
    {
        var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "Users/AuthenticateByName");
        request.Headers.TryAddWithoutValidation(AuthHelper.AuthHeaderName, AuthHelper.DummyAuthHeader);
        request.Content = JsonContent.Create(new AuthenticateUserByName { Username = name, Pw = password }, options: JsonDefaults.Options);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    internal sealed record Started(string Code, string Secret);
}
