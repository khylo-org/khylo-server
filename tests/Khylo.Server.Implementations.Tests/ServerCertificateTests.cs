using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Khylo.Server.Core;
using Xunit;

namespace Khylo.Server.Implementations.Tests;

public sealed class ServerCertificateTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("khylo-cert").FullName;

    public static TheoryData<string> Kinds => new("one file", "key beside it", "privkey.pem", "encrypted key", "pfx", "pfx with password");

    public void Dispose() => Directory.Delete(_folder, true);

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Load_SelfSigned_ServesARealSecureConnection(string kind)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=home", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        // Long expired, to show that the dates don't stop it either
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddYears(-3), DateTimeOffset.UtcNow.AddYears(-1));
        var (path, password) = Write(kind, made, key);

        var (certificate, chain) = ServerCertificate.Load(path, password);
        using (certificate)
        {
            Assert.True(certificate.HasPrivateKey);
            Assert.Null(chain);

            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var serving = ServeAsync(listener, certificate);

            using var client = new TcpClient();
            await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, TestContext.Current.CancellationToken);
            await using var secure = new SslStream(client.GetStream(), false, (_, shown, _, _) => shown?.GetCertHashString() == made.GetCertHashString());
            await secure.AuthenticateAsClientAsync("anything");
            Assert.Equal(42, secure.ReadByte());
            await serving;
        }
    }

    [Fact]
    public void Load_PemWithoutKey_Throws()
    {
        using var key = RSA.Create(2048);
        using var made = new CertificateRequest("CN=home", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));
        var path = Path.Combine(_folder, "lonely.crt");
        File.WriteAllText(path, made.ExportCertificatePem());
        Assert.Throws<FileNotFoundException>(() => ServerCertificate.Load(path, null));
    }

    private static async Task ServeAsync(TcpListener listener, X509Certificate2 certificate)
    {
        using var accepted = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
        await using var server = new SslStream(accepted.GetStream());
        await server.AuthenticateAsServerAsync(certificate);
        await server.WriteAsync(new byte[] { 42 }, TestContext.Current.CancellationToken);
    }

    private (string Path, string? Password) Write(string kind, X509Certificate2 made, RSA key)
    {
        string At(string name) => Path.Combine(_folder, name);
        switch (kind)
        {
            case "one file":
                File.WriteAllText(At("khylo.pem"), made.ExportCertificatePem() + "\n" + key.ExportPkcs8PrivateKeyPem());
                return (At("khylo.pem"), null);
            case "key beside it":
                File.WriteAllText(At("khylo.crt"), made.ExportCertificatePem());
                File.WriteAllText(At("khylo.key"), key.ExportRSAPrivateKeyPem());
                return (At("khylo.crt"), null);
            case "privkey.pem":
                File.WriteAllText(At("fullchain.pem"), made.ExportCertificatePem());
                File.WriteAllText(At("privkey.pem"), key.ExportPkcs8PrivateKeyPem());
                return (At("fullchain.pem"), null);
            case "encrypted key":
                File.WriteAllText(At("khylo.cer"), made.ExportCertificatePem());
                File.WriteAllText(At("khylo.key"), key.ExportEncryptedPkcs8PrivateKeyPem("secret", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000)));
                return (At("khylo.cer"), "secret");
            default:
                var password = kind == "pfx" ? null : "secret";
                File.WriteAllBytes(At("khylo.pfx"), made.Export(X509ContentType.Pkcs12, password));
                return (At("khylo.pfx"), password);
        }
    }
}
