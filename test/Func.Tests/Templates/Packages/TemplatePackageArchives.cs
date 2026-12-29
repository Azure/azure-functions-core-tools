// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using NuGet.Packaging.Signing;

namespace Azure.Functions.Cli.Tests.Templates.Packages;

/// <summary>
/// Builds minimal FuncTemplate package archives, optionally author-signed, for template package tests.
/// </summary>
internal static class TemplatePackageArchives
{
    internal static byte[] MakeArchive(
        string version = "1.0.0", string types = "FuncTemplate", string id = "test.templates",
        bool includeTemplate = true, bool invalidHost = false, bool includeSecondTemplate = false)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var writer = new StreamWriter(archive.CreateEntry("test.templates.nuspec").Open()))
            {
                writer.Write($"""
                    <package><metadata><id>{id}</id><version>{version}</version><authors>test</authors>
                    <description>Test templates</description><packageTypes>
                    {string.Join("", types.Split(',').Select(type => $"<packageType name=\"{type}\" />"))}
                    </packageTypes></metadata></package>
                    """);
            }

            if (includeTemplate)
            {
                string templateRoot = includeSecondTemplate ? "content/first" : "content";
                using (var writer = new StreamWriter(archive.CreateEntry($"{templateRoot}/.template.config/template.json").Open()))
                {
                    writer.Write($$$"""{"identity":"Test.{{{version}}}","name":"Test","shortName":"test","tags":{"type":"item"}}""");
                }

                using (var writer = new StreamWriter(archive.CreateEntry($"{templateRoot}/Test.txt").Open()))
                {
                    writer.Write(version);
                }

                if (invalidHost)
                {
                    using var writer = new StreamWriter(archive.CreateEntry($"{templateRoot}/.template.config/func.host.json").Open());
                    writer.Write("{not json");
                }

                if (includeSecondTemplate)
                {
                    using (var writer = new StreamWriter(archive.CreateEntry("content/second/.template.config/template.json").Open()))
                    {
                        writer.Write("""{"identity":"Test.Timer","name":"Timer trigger","shortName":["timer","clock"],"tags":{"type":"item","language":"Python","stack":"python"}}""");
                    }

                    using var contentWriter = new StreamWriter(archive.CreateEntry("content/second/Timer.txt").Open());
                    contentWriter.Write("Timer");
                }
            }
        }

        return output.ToArray();
    }

    internal static async Task<(byte[] Archive, string AuthorFingerprint)> SignArchiveAsync(byte[] archive)
    {
        using var rootKey = RSA.Create(2048);
        var rootRequest = new CertificateRequest("CN=Template Tests Root", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        using var root = rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(3));
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Template Tests Author", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.3")], true));
        using var certificate = request.Create(root, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1),
            RandomNumberGenerator.GetBytes(16));
        using var author = certificate.CopyWithPrivateKey(key);
        using var signingCertificate = new X509Certificate2(author);
        using var signRequest = new AuthorSignPackageRequest(signingCertificate, NuGet.Common.HashAlgorithmName.SHA256);
        using var input = new MemoryStream(archive);
        using var output = new MemoryStream();
        using (var signed = new SignedPackageArchive(input, output))
        {
            byte[] hash = await signed.GetArchiveHashAsync(NuGet.Common.HashAlgorithmName.SHA256, TestContext.Current.CancellationToken);
            var content = new SignatureContent(SigningSpecifications.V1, NuGet.Common.HashAlgorithmName.SHA256, Convert.ToBase64String(hash));
            var cms = new SignedCms(new ContentInfo(content.GetBytes()));
            var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, author)
            {
                IncludeOption = X509IncludeOption.EndCertOnly,
                DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"),
            };
            signer.Certificates.Add(root);
            foreach (CryptographicAttributeObject attribute in SigningUtility.CreateSignedAttributes(signRequest, [author, root]))
            {
                signer.SignedAttributes.Add(attribute);
            }

            cms.ComputeSignature(signer);
            using var signature = new MemoryStream(cms.Encode());
            await signed.AddSignatureAsync(signature, TestContext.Current.CancellationToken);
        }

        return (output.ToArray(), author.GetCertHashString(HashAlgorithmName.SHA256));
    }
}
