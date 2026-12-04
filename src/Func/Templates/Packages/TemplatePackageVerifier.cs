// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using System.Xml;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Packaging.Signing;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Verifies archive integrity and package identity without scanning template content.
/// </summary>
internal class TemplatePackageVerifier
{
    /// <summary>
    /// Accepts unsigned archives, verifies signed content, and requires a matching FuncTemplate package.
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

            if (await reader.GetPrimarySignatureAsync(cancellationToken) is not null)
            {
                PackageSignatureVerifier verifier = new([new IntegrityVerificationProvider()]);
                VerifySignaturesResult result = await verifier.VerifySignaturesAsync(
                    reader, SignedPackageVerifierSettings.GetVerifyCommandDefaultPolicy(), cancellationToken);
                if (!result.IsValid)
                {
                    throw new TemplatePackageException($"Template package '{packageId}' failed signed content integrity verification.");
                }
            }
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
}
