// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Hosting;

namespace Azure.Functions.Cli.Commands;

internal sealed class LegacyInitCommand : FuncCliCommand, IBuiltInCommand
{
    public LegacyInitCommand()
        : base("init", "Use func new app to initialize a project.")
    {
        Hidden = true;
        TreatUnmatchedTokensAsErrors = false;
        SetAction(int (_) => throw new GracefulException(
            "'func init' has moved. Run 'func new app' for the default project template (or to adopt an existing project) or 'func new <template>' for a named template.",
            isUserError: true));
    }
}
