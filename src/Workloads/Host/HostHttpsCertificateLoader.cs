// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Azure.Functions.Cli.Workloads.Host;

internal class HostHttpsCertificateLoader
{
    internal virtual async Task<HostHttpsCertificate> LoadAsync(HostHttpsOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        string? password = null;
        if (options.PasswordFilePath is { } passwordFile)
        {
            try
            {
                password = (await File.ReadAllTextAsync(passwordFile, cancellationToken)).TrimEnd('\r', '\n');
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new HostHttpsException("Cannot read the HTTPS certificate password file. Check --cert-password-file and its permissions.", ex);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        X509Certificate2Collection certificates;
        try
        {
            // Schannel needs a user key container, and macOS needs a keychain. Neither needs PersistKeySet.
            X509KeyStorageFlags flags = OperatingSystem.IsWindows()
                ? X509KeyStorageFlags.UserKeySet
                : OperatingSystem.IsMacOS() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet;
            certificates = X509CertificateLoader.LoadPkcs12CollectionFromFile(options.CertificatePath, password, flags);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            throw new HostHttpsException("Cannot load the HTTPS certificate. Check that --cert points to a readable PFX file "
                + "and that --cert-password-file contains the correct password if one is required.", ex);
        }

        X509Certificate2[] identities = [.. certificates.Cast<X509Certificate2>().Where(certificate => certificate.HasPrivateKey)];
        if (identities.Length != 1)
        {
            foreach (X509Certificate2 certificate in certificates)
            {
                certificate.Dispose();
            }

            throw new HostHttpsException("The HTTPS PFX must contain exactly one certificate with a private key.");
        }

        certificates.Remove(identities[0]);
        return new HostHttpsCertificate(identities[0], certificates);
    }
}
