// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using System.Xml;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using NuGet.Common;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Packaging.Signing;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Verifies package identity, archive integrity, and publisher trust without scanning template content.
/// </summary>
internal class TemplatePackageVerifier
{
    /// <summary>
    /// Requires a matching FuncTemplate package signed by a trusted publisher.
    /// </summary>
    /// <exception cref="TemplatePackageException">The archive, signature, identity, or package types are invalid.</exception>
    public virtual async Task VerifyAsync(Stream archive, string packageId, NuGetVersion version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentNullException.ThrowIfNull(version);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using PackageArchiveReader reader = new(archive, leaveStreamOpen: true);
            PackageIdentity identity = await reader.GetIdentityAsync(cancellationToken);
            if (!string.Equals(identity.Id, packageId, StringComparison.OrdinalIgnoreCase) || identity.Version != version)
            {
                throw new TemplatePackageException($"The downloaded archive does not match '{packageId}' {version}. Check --source.");
            }

            IEnumerable<PackageType> types = await reader.GetPackageTypesAsync(cancellationToken);
            if (!types.Any(type => string.Equals(type.Name, TemplateCatalog.PackageType, StringComparison.OrdinalIgnoreCase))
                || types.Any(type => !string.Equals(type.Name, TemplateCatalog.PackageType, StringComparison.OrdinalIgnoreCase)))
            {
                throw new TemplatePackageException($"'{packageId}' must be a FuncTemplate package.");
            }

            await VerifyPublisherAsync(reader, packageId, cancellationToken);
        }
        catch (Exception ex) when (ex is CryptographicException or PackagingException or InvalidDataException or XmlException or ArgumentException)
        {
            throw new TemplatePackageException("The template archive is malformed or its signature is invalid.", ex);
        }
        finally
        {
            archive.Position = 0;
        }
    }

    protected virtual async Task VerifyPublisherAsync(PackageArchiveReader reader, string packageId, CancellationToken cancellationToken)
    {
        PrimarySignature? signature = await reader.GetPrimarySignatureAsync(cancellationToken);
        if (signature?.Type != SignatureType.Author)
        {
            throw new TemplatePackageException(
                $"Template package '{packageId}' requires a primary author signature. Use a package signed by an approved publisher.");
        }

        VerifySignaturesResult result = await CreateVerifier().VerifySignaturesAsync(reader, CreateVerifierSettings(), cancellationToken);
        if (!result.IsValid)
        {
            throw new TemplatePackageException(DescribeVerificationFailure(packageId, result));
        }
    }

    protected virtual PackageSignatureVerifier CreateVerifier() => PackageAuthorSignaturePolicy.CreateVerifier();

    protected virtual SignedPackageVerifierSettings CreateVerifierSettings() => PackageAuthorSignaturePolicy.CreateSettings();

    private static string DescribeVerificationFailure(string packageId, VerifySignaturesResult result)
    {
        ILogMessage[] issues = [.. result.Results.SelectMany(verification => verification.GetErrorIssues())];
        List<string> message = [$"Template package '{packageId}' failed publisher verification."];
        message.AddRange(issues.Select(issue => DiagnosticUrlRedactor.RedactText(issue.Message)).Distinct());
        bool publisherNotApproved = issues.Any(issue => issue.Code == NuGetLogCode.NU3034);
        if (publisherNotApproved)
        {
            message.Add("Use a package signed by an approved publisher.");
        }

        if (issues.Any(issue => issue.Code is NuGetLogCode.NU3018 or NuGetLogCode.NU3028))
        {
            message.Add("If the signing certificate is not trusted, check your system certificate trust store. "
                + "If certificate status could not be checked, verify that your network or proxy can reach certificate-status endpoints, then retry.");
        }
        else if (!publisherNotApproved)
        {
            message.Add("Obtain a fresh copy from the publisher and retry.");
        }

        return string.Join(" ", message);
    }
}
