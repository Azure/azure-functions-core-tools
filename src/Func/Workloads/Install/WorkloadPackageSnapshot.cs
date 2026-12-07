// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Workloads.Install;

internal sealed class WorkloadPackageSnapshot(IDirectory directory, IFile file, Stream guard) : IDisposable
{
    private readonly IDirectory _directory = directory ?? throw new ArgumentNullException(nameof(directory));
    private readonly IFile _file = file ?? throw new ArgumentNullException(nameof(file));
    private readonly Stream _guard = guard ?? throw new ArgumentNullException(nameof(guard));

    public string Path => _file.FullName;

    public void Dispose()
    {
        _guard.Dispose();
        try
        {
            _directory.Delete(recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temporary-file cleanup failure must not hide verification failure or cancellation.
        }
    }
}
