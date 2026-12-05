// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.DotNet;

internal sealed class DotNetProjectStack(StackDescriptor descriptor) : IProjectStack
{
    internal static LanguageDescriptor CSharp { get; } = new("csharp", "C#", "c#");
    internal static LanguageDescriptor FSharp { get; } = new("fsharp", "F#", "f#");

    public StackDescriptor Descriptor { get; } = descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public IReadOnlyList<LanguageDescriptor> SupportedLanguages { get; } = [CSharp, FSharp];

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
            ProjectInitOperation.Create when context.Language == CSharp => new("Azure.Functions.Cli.DotNet.Project.CSharp"),
            ProjectInitOperation.Create when context.Language == FSharp => new("Azure.Functions.Cli.DotNet.Project.FSharp"),
            ProjectInitOperation.Create => throw new ArgumentException("The selected language is not supported by this stack.", nameof(context)),
            ProjectInitOperation.Adopt => new((string?)null),
            _ => throw new ArgumentException("The init operation is not supported.", nameof(context)),
        };
    }
}
