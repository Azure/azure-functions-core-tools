// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Templates.Packages;
using NuGet.Common;
using NuGet.Packaging.Signing;

namespace Azure.Functions.Cli.Tests.Templates.Packages;

internal sealed class AllowlistedFixtureTemplatePackageVerifier(string signerFingerprint, string approvedFingerprint) : TemplatePackageVerifier
{
    protected override PackageSignatureVerifier CreateVerifier()
        => PackageAuthorSignaturePolicy.CreateVerifier(
            [approvedFingerprint],
            new SignatureTrustAndValidityVerificationProvider([new(signerFingerprint, HashAlgorithmName.SHA256)]));

    protected override SignedPackageVerifierSettings CreateVerifierSettings()
        => PackageAuthorSignaturePolicy.CreateSettings(RevocationMode.Offline, allowUnknownRevocation: true);
}
