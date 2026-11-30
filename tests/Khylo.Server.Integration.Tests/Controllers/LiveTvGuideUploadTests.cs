using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Khylo.Server.Integration.Tests.Controllers;

/// <summary>
/// Uploading a program guide (XMLTV) file, the way Live TV in the dashboard and first-time setup send it.
/// </summary>
public sealed class LiveTvGuideUploadTests : IClassFixture<KhyloApplicationFactory>
{
    private const string Path = "LiveTv/ListingProviders/Xmltv/Upload";

    private readonly KhyloApplicationFactory _factory;

    public LiveTvGuideUploadTests(KhyloApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Upload_SavesTheGuideFileAndRefusesOtherFiles()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(await AuthHelper.CompleteStartupAsync(client));

        static MultipartFormDataContent Form(string fileName, string content)
        {
            var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", fileName);
            return form;
        }

        // A guide file is saved on the server, and the path it was saved at comes back
        const string Guide = "<?xml version=\"1.0\"?><tv><channel id=\"one\"><display-name>One</display-name></channel></tv>";
        using (var form = Form("My Provider guide.xml", Guide))
        using (var response = await client.PostAsync(Path, form, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var saved = body.RootElement.GetProperty("Path").GetString();
            Assert.NotNull(saved);
            Assert.EndsWith(".xml", saved, System.StringComparison.Ordinal);
            Assert.Equal(Guide, await File.ReadAllTextAsync(saved, cancellationToken));
        }

        // Something that isn't a guide file is refused
        using (var form = Form("notes.txt", "hello"))
        using (var response = await client.PostAsync(Path, form, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        // So is a request without a file
        using (var empty = new MultipartFormDataContent())
        {
            empty.Add(new StringContent("x"), "other");
            using var response = await client.PostAsync(Path, empty, cancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }
}
