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
/// What the separate-admin tests share: signing in and calling the in-memory server.
/// </summary>
internal static class SeparateAdminHelpers
{
    internal const string Password = "a-long-enough-password";

    private static readonly JsonSerializerOptions _json = JsonDefaults.Options;

    internal static async Task<HttpClient> SignInAsync(KhyloApplicationFactory factory, string name, string password, string device)
    {
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "Users/AuthenticateByName");
        request.Headers.TryAddWithoutValidation(AuthHelper.AuthHeaderName, AuthHelper.DummyAuthHeader.Replace("69420", device, StringComparison.Ordinal));
        request.Content = JsonContent.Create(new AuthenticateUserByName { Username = name, Pw = password }, options: _json);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var token = await ReadTokenAsync(response);
        client.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, AuthHelper.DummyAuthHeader.Replace("69420", device, StringComparison.Ordinal) + ", Token=" + token);
        return client;
    }

    internal static async Task<string> ReadTokenAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return body.RootElement.GetProperty("AccessToken").GetString()!;
    }

    internal static async Task<T> GetAsync<T>(HttpClient client, string path)
        => (await client.GetFromJsonAsync<T>(path, _json, TestContext.Current.CancellationToken))!;

    internal static async Task<HttpStatusCode> PostAsync(HttpClient client, string path, object body)
    {
        using var response = await client.PostAsJsonAsync(path, body, _json, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    internal static async Task<T> PostForAsync<T>(HttpClient client, string path, object body)
    {
        using var response = await client.PostAsJsonAsync(path, body, _json, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>(_json, TestContext.Current.CancellationToken))!;
    }
}
