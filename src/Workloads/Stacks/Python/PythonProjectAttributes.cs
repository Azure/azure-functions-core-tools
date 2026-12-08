// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Python;

internal sealed record PythonProjectAttributes(
    PythonPackageManager? PackageManager, bool IsUvWorkspaceMember, bool HasV2ProgrammingModel = false)
{
    internal IEnumerable<KeyValuePair<string, string>> ToEnumerable()
    {
        if (PackageManager is { } manager)
        {
            yield return new("packageManager", manager switch
            {
                PythonPackageManager.Pip => "pip",
                PythonPackageManager.Uv => "uv",
                _ => throw new InvalidOperationException($"Unexpected Python package manager '{manager}'."),
            });
        }

        if (IsUvWorkspaceMember)
        {
            yield return new("uvWorkspace", "member");
        }

        if (HasV2ProgrammingModel)
        {
            yield return new("programmingModel", "v2");
        }
    }
}
