// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Templates.PostActions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

namespace Azure.Functions.Cli.Workloads.Tests.Fixtures.Default;

public class PostActionWorkload : Workload
{
    public override void Configure(FunctionsCliBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddTemplateComponent<Processor>();
    }

    public sealed class Failing : PostActionWorkload
    {
        public override void Configure(FunctionsCliBuilder builder)
        {
            base.Configure(builder);
            throw new InvalidOperationException("Fixture failure after registration.");
        }
    }

    private sealed class Processor : RestorePostAction
    {
        public override bool CanProcess(PostActionSelectionContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return string.Equals(context.Stack, "fixture", StringComparison.OrdinalIgnoreCase)
                && string.Equals(context.Language, "Fixture", StringComparison.OrdinalIgnoreCase);
        }

        protected override Task<bool> RestoreAsync(PostActionContext context, IFile target, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!context.Action.Args.TryGetValue("fixture", out string? value)
                || value != "run"
                || !context.Action.Args.TryGetValue("expectedTarget", out string? expectedTarget))
            {
                return Task.FromResult(false);
            }

            IConfigurationSection section = context.Configuration.GetSection("TEMPLATE_ENGINE_DISABLE_FILEWATCHER");
            IChangeToken reloadToken = section.GetReloadToken();
            if (section.Value != "1" || reloadToken.HasChanged
                || !context.TryGetHostParamDefault("WorkingDirectory", out string? workingDirectory)
                || workingDirectory != context.Outputs.OutputDirectory.FullName)
            {
                return Task.FromResult(false);
            }

            string expectedPath = context.Outputs.OutputDirectory.GetFile(expectedTarget).FullName;
            return Task.FromResult(string.Equals(target.FullName, expectedPath, StringComparison.Ordinal));
        }
    }
}
