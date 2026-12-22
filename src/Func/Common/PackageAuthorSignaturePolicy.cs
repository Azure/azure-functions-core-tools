// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using NuGet.Common;
using NuGet.Packaging.Signing;

namespace Azure.Functions.Cli.Common;

internal static class PackageAuthorSignaturePolicy
{
    internal static IReadOnlyList<string> PublisherFingerprints { get; } =
    [
        "3F9001EA83C560D712C24CF213C3D312CB3BFF51EE89435D3430BD06B5D0EECE",
        "AA12DA22A49BCE7D5C1AE64CC1F3D892F150DA76140F210ABD2CBFFCA2C18A27",
        "566A31882BE208BE4422F7CFD66ED09F5D4524A5994F50CCC8B05EC0528C1353",
        "9A1B131BEE0605433056A4EA3815478A8E177961A968C6C0027C1093D1FEB630",
    ];

    internal static PackageSignatureVerifier CreateVerifier()
        => CreateVerifier(PublisherFingerprints, new SignatureTrustAndValidityVerificationProvider());

    internal static PackageSignatureVerifier CreateVerifier(
        IEnumerable<string> publisherFingerprints, SignatureTrustAndValidityVerificationProvider certificateVerifier)
    {
        CertificateHashAllowListEntry[] publisherEntries = [.. publisherFingerprints.Select(fingerprint =>
            new CertificateHashAllowListEntry(
                VerificationTarget.Author,
                SignaturePlacement.PrimarySignature,
                fingerprint,
                HashAlgorithmName.SHA256))];

        return new([
            new IntegrityVerificationProvider(),
            certificateVerifier,
            new AllowListVerificationProvider(publisherEntries, requireNonEmptyAllowList: true),
        ]);
    }

    internal static SignedPackageVerifierSettings CreateSettings(
        RevocationMode revocationMode = RevocationMode.Online, bool allowUnknownRevocation = false)
        => new(
            allowUnsigned: false,
            allowIllegal: false,
            allowUntrusted: false,
            allowIgnoreTimestamp: false,
            allowMultipleTimestamps: false,
            allowNoTimestamp: true,
            allowUnknownRevocation: allowUnknownRevocation,
            reportUnknownRevocation: !allowUnknownRevocation,
            verificationTarget: VerificationTarget.Author,
            signaturePlacement: SignaturePlacement.PrimarySignature,
            repositoryCountersignatureVerificationBehavior: SignatureVerificationBehavior.Never,
            revocationMode: revocationMode);
}
