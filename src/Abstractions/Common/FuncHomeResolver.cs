// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;

namespace Azure.Functions.Cli.Abstractions.Common;

/// <summary>
/// Resolves the Azure Functions CLI home directory (the on-disk root the CLI persists
/// configuration, profiles, caches, workloads, etc. under). The only
/// configurable input is the <see cref="Constants.FuncHomeEnvironmentVariable"/>
/// environment variable; everything else (config files, command-line options)
/// is intentionally ignored so the home cannot be redirected by anything
/// other than an explicit process env var.
/// </summary>
public static class FuncHomeResolver
{
    private const string BesideBinaryMetadataKey = "FuncHomeBesideBinary";

    /// <summary>
    /// Returns the env-var override if explicitly set to a non-whitespace
    /// value, otherwise the default home: <c>~/<see cref="Constants.FuncHomeDirectoryName"/></c>,
    /// or the executable's directory when the entry assembly was built with
    /// <c>FuncHomeBesideBinary=true</c>. Result is normalized with
    /// <see cref="Path.GetFullPath(string)"/>.
    /// </summary>
    public static string Resolve() => Resolve(IsBesideBinaryBuild());

    internal static string Resolve(bool besideBinary)
    {
        string? configured = Environment.GetEnvironmentVariable(Constants.FuncHomeEnvironmentVariable);

        string home = string.IsNullOrWhiteSpace(configured)
            ? GetDefaultHome(besideBinary)
            : configured;

        return Path.GetFullPath(home);
    }

    private static string GetDefaultHome(bool besideBinary) => besideBinary
        ? AppContext.BaseDirectory
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Constants.FuncHomeDirectoryName);

    // Isolates per-build state (e.g. nightlies) so a new install never loads workloads from an older one.
    private static bool IsBesideBinaryBuild() =>
        Assembly.GetEntryAssembly()?.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Any(a => a.Key == BesideBinaryMetadataKey && bool.TryParse(a.Value, out bool value) && value) == true;
}
