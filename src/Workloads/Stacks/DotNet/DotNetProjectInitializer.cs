// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.DotNet;

/// <summary>
/// Provides .NET stack metadata for template-based project initialization.
/// </summary>
internal sealed class DotNetProjectInitializer(DotNetProjectStack stack) : IProjectInitializer
{
    public IProjectStack Stack { get; } = stack ?? throw new ArgumentNullException(nameof(stack));

    public bool RequiresProjectTemplate => true;

    public IReadOnlyList<Option> GetInitOptions(IInitOptionRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        return [];
    }

    public Task InitializeAsync(InitContext context, ParseResult parseResult, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(parseResult);

        throw new NotSupportedException(".NET projects must be created with the template engine.");
    }
}
