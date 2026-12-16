// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Parsing;

namespace Azure.Functions.Cli.Commands;

internal static class CommandLineValidationExtensions
{
    internal static void RequireNotEmpty(this Argument<string> argument, string message)
    {
        ArgumentNullException.ThrowIfNull(argument);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        argument.Validators.Add(result =>
        {
            if (string.IsNullOrWhiteSpace(result.GetValue(argument)))
            {
                result.AddError(message);
            }
        });
    }

    internal static void AcceptStringsOnly<TEnum>(this Option<TEnum> option)
        where TEnum : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(option);
        string[] names = Enum.GetNames<TEnum>();
        option.Validators.Add(result =>
        {
            foreach (Token token in result.Tokens)
            {
                if (!names.Contains(token.Value, StringComparer.OrdinalIgnoreCase))
                {
                    result.AddError(
                        $"'{token.Value}' is not a valid value for {option.Name}. Use one of: {string.Join(", ", names.Select(n => n.ToLowerInvariant()))}.");
                }
            }
        });
    }
}
