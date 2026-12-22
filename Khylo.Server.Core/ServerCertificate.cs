#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;

namespace Khylo.Server.Core;

/// <summary>
/// Reads the server's own certificate: a PKCS#12 bundle (.pfx, .p12), or PEM text, which is what most tools that make
/// self-signed certificates write. Who signed it, its name and its dates don't matter here: the owner chose it.
/// </summary>
public static class ServerCertificate
{
    /// <summary>Reads a certificate and its private key.</summary>
    /// <param name="path">The certificate file.</param>
    /// <param name="password">The file's password, or null.</param>
    /// <returns>The certificate, and the other certificates that came with it, to send along.</returns>
    public static (X509Certificate2 Certificate, X509Certificate2Collection? Chain) Load(string path, string? password)
    {
        if (!IsPem(path))
        {
            return (X509CertificateLoader.LoadPkcs12FromFile(path, password, X509KeyStorageFlags.UserKeySet), null);
        }

        var keyPath = FindKey(path);
        using var pem = string.IsNullOrEmpty(password) || !IsEncrypted(keyPath)
            ? X509Certificate2.CreateFromPemFile(path, keyPath)
            : X509Certificate2.CreateFromEncryptedPemFile(path, password, keyPath);

        // Windows can't use a key that only lives in memory, so it goes through a bundle
        var certificate = X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.UserKeySet);

        var chain = new X509Certificate2Collection();
        chain.ImportFromPemFile(path);
        foreach (var same in chain.Where(c => c.Thumbprint == certificate.Thumbprint).ToArray())
        {
            chain.Remove(same);
            same.Dispose();
        }

        return (certificate, chain.Count > 0 ? chain : null);
    }

    private static bool IsPem(string path)
    {
        // Text certificates come with any of several endings, so look inside
        using var reader = new StreamReader(path);
        var start = new char[64 * 1024];
        var length = reader.ReadBlock(start, 0, start.Length);
        return new string(start, 0, length).Contains("-----BEGIN ", StringComparison.Ordinal);
    }

    private static bool IsEncrypted(string keyPath)
    {
        var text = File.ReadAllText(keyPath);
        return text.Contains("BEGIN ENCRYPTED PRIVATE KEY", StringComparison.Ordinal);
    }

    // The key is in the same file, or beside it: khylo.key for khylo.crt, or under one of the usual names
    private static string FindKey(string path)
    {
        if (File.ReadAllText(path).Contains("PRIVATE KEY-----", StringComparison.Ordinal))
        {
            return path;
        }

        var folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(path);
        return new[] { name + ".key", name + "-key.pem", name + ".key.pem", "privkey.pem", "key.pem" }
            .Select(n => Path.Combine(folder, n))
            .FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("The certificate has no private key in it, and there is no " + name + ".key, privkey.pem or key.pem beside it.");
    }
}
