// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using Azure.Functions.Cli.Templates.Packages;
using NuGet.Packaging;
using NuGet.Packaging.Signing;

namespace Azure.Functions.Cli.Tests.Templates.Packages;

internal sealed class AllowlistedFixtureTemplatePackageVerifier : TemplatePackageVerifier
{
    protected override async Task VerifyPublisherAsync(PackageArchiveReader reader, string packageId, CancellationToken cancellationToken)
    {
        PrimarySignature? signature = await reader.GetPrimarySignatureAsync(cancellationToken);
        if (signature?.Type != SignatureType.Author)
        {
            throw new TemplatePackageException($"Template package '{packageId}' requires a primary author signature.");
        }

        string fingerprint = signature.SignerInfo.Certificate!.GetCertHashString(HashAlgorithmName.SHA256);
        KeyValuePair<string, NuGet.Common.HashAlgorithmName>[] trustedRootFingerprints =
        [
            new(fingerprint, NuGet.Common.HashAlgorithmName.SHA256),
        ];
        PackageSignatureVerifier verifier = new([
            new IntegrityVerificationProvider(),
            new SignatureTrustAndValidityVerificationProvider(trustedRootFingerprints),
            new AllowListVerificationProvider(
                [new CertificateHashAllowListEntry(
                    VerificationTarget.Author,
                    SignaturePlacement.PrimarySignature,
                    fingerprint,
                    NuGet.Common.HashAlgorithmName.SHA256)],
                requireNonEmptyAllowList: true),
        ]);
        SignedPackageVerifierSettings settings = new(
            allowUnsigned: false,
            allowIllegal: false,
            allowUntrusted: false,
            allowIgnoreTimestamp: false,
            allowMultipleTimestamps: false,
            allowNoTimestamp: true,
            allowUnknownRevocation: true,
            reportUnknownRevocation: false,
            verificationTarget: VerificationTarget.Author,
            signaturePlacement: SignaturePlacement.PrimarySignature,
            repositoryCountersignatureVerificationBehavior: SignatureVerificationBehavior.Never,
            revocationMode: NuGet.Common.RevocationMode.Offline);
        VerifySignaturesResult result = await verifier.VerifySignaturesAsync(reader, settings, cancellationToken);
        if (!result.IsValid)
        {
            throw new TemplatePackageException($"Template package '{packageId}' failed test publisher verification.");
        }
    }
}
