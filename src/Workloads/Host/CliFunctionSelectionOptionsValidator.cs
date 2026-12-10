// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Options;

namespace Azure.Functions.Cli.Workloads.Host;

internal sealed class CliFunctionSelectionOptionsValidator : IValidateOptions<CliFunctionSelectionOptions>
{
    public const string BlankNameFailure = "Pass non-empty function names to --functions.";

    public ValidateOptionsResult Validate(string? name, CliFunctionSelectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return options.Functions.Any(string.IsNullOrWhiteSpace) ? ValidateOptionsResult.Fail(BlankNameFailure) : ValidateOptionsResult.Success;
    }
}
