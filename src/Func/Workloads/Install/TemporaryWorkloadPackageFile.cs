// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Workloads.Install;

internal sealed class TemporaryWorkloadPackageFile(IFile file) : IDisposable
{
    private readonly IFile _file = file ?? throw new ArgumentNullException(nameof(file));

    public string Path => _file.FullName;

    public void Dispose()
    {
        try
        {
            _file.Delete();
        }
        catch
        {
            // Temporary package cleanup is best-effort; the operating system reaps abandoned files.
        }
    }
}
