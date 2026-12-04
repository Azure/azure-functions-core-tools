// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.Node;

internal sealed class NodeProjectStack(StackDescriptor descriptor) : IProjectStack
{
    internal static LanguageDescriptor JavaScript { get; } = new("javascript", "JavaScript", "js");
    internal static LanguageDescriptor TypeScript { get; } = new("typescript", "TypeScript", "ts");

    public StackDescriptor Descriptor { get; } = descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public IReadOnlyList<LanguageDescriptor> SupportedLanguages { get; } = [JavaScript, TypeScript];

    public ValueTask<string?> GetInitTemplateAsync(ProjectInitContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        if (!SupportedLanguages.Contains(context.Language))
        {
            throw new ArgumentException("The selected language is not supported by this stack.", nameof(context));
        }

        return context.Operation switch
        {
            ProjectInitOperation.Create => new(context.Language == JavaScript
                ? "Azure.Functions.Cli.Node.Project.JavaScript" : "Azure.Functions.Cli.Node.Project.TypeScript"),
            ProjectInitOperation.Adopt => new((string?)null),
            _ => throw new ArgumentException("The init operation is not supported.", nameof(context)),
        };
    }
}
