// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Hosting;

namespace Azure.Functions.Cli.Commands;

internal sealed class LegacyInitCommand : FuncCliCommand, IBuiltInCommand
{
    public LegacyInitCommand()
        : base("init", $"Use {Constants.CliName} new app to initialize a project.")
    {
        Hidden = true;
        TreatUnmatchedTokensAsErrors = false;
        SetAction(int (_) => throw new GracefulException(
            $"'{Constants.CliName} init' has moved. Run '{Constants.CliName} new app' for the default project template (or to adopt an existing project) or '{Constants.CliName} new <template>' for a named template.",
            isUserError: true));
    }
}
