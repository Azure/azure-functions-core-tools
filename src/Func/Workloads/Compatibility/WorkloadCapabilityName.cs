// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// Syntax rules for capability identifiers such as <c>functions-reporter.raw-writers.v1</c>.
/// </summary>
internal static class WorkloadCapabilityName
{
    /// <summary>
    /// Returns <see langword="true"/> for non-empty identifiers made of lowercase letters and digits,
    /// with single '.' or '-' separators between segments.
    /// </summary>
    public static bool IsValid(string? value)
    {
        if (string.IsNullOrEmpty(value) || !IsAlphanumeric(value[0]) || !IsAlphanumeric(value[^1]))
        {
            return false;
        }

        for (int i = 1; i < value.Length; i++)
        {
            char current = value[i];
            if (IsAlphanumeric(current))
            {
                continue;
            }

            if (current is not ('.' or '-') || !IsAlphanumeric(value[i - 1]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAlphanumeric(char c) => c is (>= 'a' and <= 'z') or (>= '0' and <= '9');
}
