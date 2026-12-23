// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Workloads.Discovery;
using NuGet.Common;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Packaging.Signing;

namespace Azure.Functions.Cli.Workloads.Install;

internal class WorkloadPackageTrust : IWorkloadPackageTrust
{
    internal static IReadOnlyList<string> PublisherFingerprints => PackageAuthorSignaturePolicy.PublisherFingerprints;

    public async Task<WorkloadPackageSnapshot> AcquireAsync(string path, bool allowUntrusted, CancellationToken cancellationToken,
        bool suggestAllowUntrusted = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string directory = Path.Combine(Path.GetTempPath(), $"func-workload-trust-{Guid.NewGuid():N}");
        string snapshotPath = Path.Combine(directory, "package.nupkg");
        FileStream? guard = null;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(directory);
            }
            else
            {
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            await using (FileStream source = new(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            await using (FileStream destination = new(snapshotPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await source.CopyToAsync(destination, cancellationToken);
            }

            // Keep the private copy alive and deny write/delete sharing while all consumers reopen it.
            guard = new FileStream(snapshotPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            await VerifyAsync(guard, allowUntrusted, suggestAllowUntrusted, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            return new WorkloadPackageSnapshot(directory, snapshotPath, guard);
        }
        catch (Exception ex)
        {
            guard?.Dispose();
            new WorkloadPackageSnapshot(directory, snapshotPath, Stream.Null).Dispose();
            if (ex is (IOException and not FileNotFoundException) or UnauthorizedAccessException)
            {
                throw new InvalidWorkloadException($"Unable to read or stage workload archive '{path}': {ex.Message}", ex);
            }

            throw;
        }
    }

    private async Task VerifyAsync(Stream stream, bool allowUntrusted, bool suggestAllowUntrusted, CancellationToken cancellationToken)
    {
        try
        {
            using PackageArchiveReader reader = new(stream, leaveStreamOpen: true);
            if (!allowUntrusted)
            {
                string id = reader.NuspecReader.GetId();
                if (!FirstPartyWorkloadPackage.IsFirstParty(id))
                {
                    throw Reject("The package id is outside the official azure.functions.cli.workloads. namespace.", suggestAllowUntrusted);
                }
            }

            PrimarySignature? signature;
            try
            {
                signature = await reader.GetPrimarySignatureAsync(cancellationToken);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                throw Reject("The package author signature timestamp is invalid.", suggestAllowUntrusted, ex);
            }

            if (signature is null && allowUntrusted)
            {
                return;
            }

            if (!allowUntrusted && (signature is null || signature.Type != SignatureType.Author))
            {
                throw Reject("A primary package author signature is required.", suggestAllowUntrusted);
            }

            PackageSignatureVerifier verifier = allowUntrusted
                ? new([new IntegrityVerificationProvider()])
                : CreateVerifier(signature!);
            VerifySignaturesResult result;
            try
            {
                SignedPackageVerifierSettings settings = allowUntrusted
                    ? CreateBypassVerifierSettings(signature!.Type == SignatureType.Author
                        ? VerificationTarget.Author
                        : VerificationTarget.Repository)
                    : CreateVerifierSettings();
                result = await verifier.VerifySignaturesAsync(reader, settings, cancellationToken);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                throw Reject("The package author signature timestamp is invalid.", suggestAllowUntrusted, ex);
            }

            if (!result.IsValid)
            {
                string details = string.Join(" ", result.Results.SelectMany(r => r.GetErrorIssues()).Select(issue => issue.Message));
                throw Reject($"The package author signature, package integrity, or timestamp is invalid. {details}", suggestAllowUntrusted);
            }
        }
        catch (Exception ex) when (ex is CryptographicException or PackagingException or InvalidDataException or System.Xml.XmlException)
        {
            throw allowUntrusted
                ? new InvalidWorkloadException("The workload archive is malformed or its signature integrity check failed.", ex)
                : Reject(reason: null, suggestAllowUntrusted, ex);
        }
    }

    protected virtual PackageSignatureVerifier CreateVerifier(PrimarySignature signature)
    {
        ArgumentNullException.ThrowIfNull(signature);
        return PackageAuthorSignaturePolicy.CreateVerifier();
    }

    internal virtual SignedPackageVerifierSettings CreateVerifierSettings()
        => PackageAuthorSignaturePolicy.CreateSettings();

    private static SignedPackageVerifierSettings CreateBypassVerifierSettings(VerificationTarget verificationTarget)
        => new(
            allowUnsigned: true,
            allowIllegal: false,
            allowUntrusted: false,
            allowIgnoreTimestamp: true,
            allowMultipleTimestamps: true,
            allowNoTimestamp: true,
            allowUnknownRevocation: true,
            reportUnknownRevocation: false,
            verificationTarget: verificationTarget,
            signaturePlacement: SignaturePlacement.PrimarySignature,
            repositoryCountersignatureVerificationBehavior: SignatureVerificationBehavior.Never,
            revocationMode: RevocationMode.Offline);

    private static InvalidWorkloadException Reject(string? reason, bool suggestAllowUntrusted, Exception? innerException = null)
    {
        const string failure = "Workload publisher verification failed";
        string message = reason is null ? $"{failure}." : $"{failure}: {reason}";
        if (suggestAllowUntrusted)
        {
            message += " Use --allow-untrusted only for explicitly trusted development packages.";
        }

        return innerException is null ? new InvalidWorkloadException(message) : new InvalidWorkloadException(message, innerException);
    }
}
