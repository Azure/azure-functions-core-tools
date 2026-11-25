// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Configuration;

internal sealed class LocalSettingsSnapshot
{
    public static LocalSettingsSnapshot Empty { get; } = new();

    public bool IsEncrypted { get; init; }

    public string? WorkerRuntimeReadError { get; init; }

    public IReadOnlyDictionary<string, string> Values { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public LocalSettingsHostSnapshot? Host { get; init; }

    public string? LoadError { get; init; }

    public IReadOnlyList<string> SkippedNonStringValueNames { get; init; } = [];

    public bool HasNonObjectValues { get; init; }

    public string? WorkerRuntime =>
        !IsEncrypted
            && Values.TryGetValue(CliConfigurationNames.WorkerRuntimeSettingName, out string? value)
                ? value
                : null;
}
