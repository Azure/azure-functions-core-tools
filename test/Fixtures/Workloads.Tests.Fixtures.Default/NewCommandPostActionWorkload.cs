// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Templates.PostActions;

namespace Azure.Functions.Cli.Workloads.Tests.Fixtures.Default;

public sealed class NewCommandPostActionWorkload : Workload
{
    public override string DisplayName => "Function creation post-action fixture";

    public override string Description => "Exercises successful and failed post actions through the CLI process.";

    public override void Configure(FunctionsCliBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddTemplateComponent<Processor>();
    }

    private sealed class Processor : IPostActionProcessor
    {
        public Guid Id => new("B5E7292B-D023-4BD0-B02F-4F271FBD8A74");

        public bool CanProcess(PostActionSelectionContext context)
            => string.Equals(context.Language, "C#", StringComparison.OrdinalIgnoreCase);

        public Task<bool> ProcessAsync(PostActionContext context, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            context.Reporter.WriteLog("Fixture processor output.");
            if (context.Arguments.TryGetValue("throws", out string? throws) && throws == "true")
            {
                throw new InvalidOperationException("Fixture processor failed.");
            }

            return Task.FromResult(context.Arguments["succeeds"] == "true");
        }
    }
}
