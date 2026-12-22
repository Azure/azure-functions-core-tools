// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using System.Xml;
using Azure.Functions.Cli.Common;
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
                $"Template package '{packageId}' requires a primary author signature. Check --source for a package from a trusted publisher.");
        }

        VerifySignaturesResult result = await PackageAuthorSignaturePolicy.CreateVerifier().VerifySignaturesAsync(
            reader, PackageAuthorSignaturePolicy.CreateSettings(), cancellationToken);
        if (!result.IsValid)
        {
            throw new TemplatePackageException(
                $"Template package '{packageId}' failed publisher verification. Check --source for a package with a valid signature from a trusted publisher.");
        }
    }
}
