// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.PowerShell;

internal sealed class PowerShellProjectStack(StackDescriptor descriptor) : IProjectStack
{
    public StackDescriptor Descriptor { get; } = descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public IReadOnlyList<LanguageDescriptor> SupportedLanguages { get; } = [new("powershell", "PowerShell", "pwsh", "ps")];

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
            ProjectInitOperation.Create => new("Azure.Functions.Cli.PowerShell.Project"),
            ProjectInitOperation.Adopt => new((string?)null),
            _ => throw new ArgumentException("The init operation is not supported.", nameof(context)),
        };
    }
}
