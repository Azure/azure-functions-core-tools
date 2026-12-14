// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Common
{
    internal static class AccessibleOutput
    {
        public static bool Enabled => Environment.GetEnvironmentVariable("FUNC_ACCESSIBLE_OUTPUT") == "1";

        public static string Row(params (string Label, string Value)[] fields)
        {
            return string.Join(", ", fields.Select(field => $"{field.Label}: {field.Value}"));
        }
    }
}
