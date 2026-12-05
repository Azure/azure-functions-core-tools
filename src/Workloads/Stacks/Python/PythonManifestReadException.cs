// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Python;

internal sealed class PythonManifestReadException(string path, Exception innerException)
    : IOException($"Could not read the Python manifest '{path}'. Restore access to the file and retry.", innerException);
