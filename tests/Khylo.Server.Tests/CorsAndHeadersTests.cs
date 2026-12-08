using System;
using System.Threading.Tasks;
using Khylo.Controller.Configuration;
using Khylo.Model.Configuration;
using Khylo.Server.Configuration;
using Khylo.Server.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Moq;
using Xunit;

namespace Khylo.Server.Tests;

public class CorsAndHeadersTests
{
    [Fact]
    public void TheFactorySetting_DoesNotAllowEveryWebsite()
    {
        var config = new ServerConfiguration { CorsHosts = ["*"], KhyloWebAddress = "khylo.example.com", KhyloHomeAddress = "http://10.0.0.5:8096/" };

        var origins = CorsPolicyProvider.AllowedOrigins(config);

        Assert.Equal(["https://khylo.example.com", "http://10.0.0.5:8096"], origins);
    }

    [Fact]
    public void ListedHosts_AreAllowed_AndNothingElse()
    {
        var config = new ServerConfiguration { CorsHosts = ["https://receiver.example.net/", "not a url", "*"] };

        Assert.Equal(["https://receiver.example.net"], CorsPolicyProvider.AllowedOrigins(config));
    }

    [Fact]
    public async Task APageFromAnotherWebsite_IsNotAllowed_TheServersOwnAddressIs()
    {
        var configuration = new ServerConfiguration { CorsHosts = ["*"], KhyloWebAddress = "https://khylo.example.com" };
        var manager = new Mock<IServerConfigurationManager>();
        manager.SetupGet(m => m.Configuration).Returns(configuration);
        var provider = new CorsPolicyProvider(manager.Object);

        var policy = await provider.GetPolicyAsync(new DefaultHttpContext(), null);

        Assert.NotNull(policy);
        Assert.False(policy.AllowAnyOrigin);
        Assert.False(policy.IsOriginAllowed("https://evil.example"));
        Assert.False(policy.IsOriginAllowed("http://khylo.example.com"));
        Assert.True(policy.IsOriginAllowed("https://khylo.example.com"));
        Assert.Contains("https://khylo.example.com", policy.Origins);
        Assert.DoesNotContain("*", policy.Origins);
    }

    [Fact]
    public async Task WithNothingConfigured_NoWebsiteIsAllowed()
    {
        var manager = new Mock<IServerConfigurationManager>();
        manager.SetupGet(m => m.Configuration).Returns(new ServerConfiguration { CorsHosts = [] });

        var policy = await new CorsPolicyProvider(manager.Object).GetPolicyAsync(new DefaultHttpContext(), null);

        Assert.NotNull(policy);
        Assert.False(policy.AllowAnyOrigin);
        Assert.Empty(policy.Origins);
        Assert.False(policy.IsOriginAllowed("https://evil.example"));
    }

    [Theory]
    [InlineData("https", "max-age=0")]
    [InlineData("http", "")]
    public async Task Https_IsNeverInsistedOn(string scheme, string expected)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = scheme;
        context.Request.Host = new HostString("khylo.example.com");
        var response = new StartingResponse();
        context.Features.Set<IHttpResponseFeature>(response);

        await new SecurityHeadersMiddleware(_ => Task.CompletedTask).Invoke(context);
        await response.StartAsync();

        // max-age=0 tells a browser to forget an earlier instruction to insist on https
        Assert.Equal(expected, context.Response.Headers.StrictTransportSecurity.ToString());
    }

    [Fact]
    public void RequireHttps_CanNotBeSwitchedOn()
        => Assert.False(new Khylo.Common.Net.NetworkConfiguration { RequireHttps = true }.RequireHttps);

    private sealed class StartingResponse : HttpResponseFeature
    {
        private Func<Task> _starting = () => Task.CompletedTask;

        public override void OnStarting(Func<object, Task> callback, object state) => _starting = () => callback(state);

        public Task StartAsync() => _starting();
    }
}
