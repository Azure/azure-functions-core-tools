// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Projects;
using Microsoft.Extensions.DependencyInjection;

namespace Azure.Functions.Cli.Workloads.Tests.Fixtures.WithCommand;

/// <summary>
/// Test fixture whose <see cref="Workloads.Workload.Configure"/> registers a
/// trivial command so integration tests can assert the command shows up on
/// the constructed root.
/// </summary>
public sealed class StubWorkload : Workloads.Workload
{
    public override void Configure(FunctionsCliBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.RegisterCommand(new HelloFromWorkloadCommand());
    }
}

public sealed class StackWorkload(StackDescriptor descriptor) : Workloads.Workload
{
    private readonly FixtureStack _stack = new(descriptor);

    public override void Configure(FunctionsCliBuilder builder) => builder.Services.AddSingleton<IProjectStack>(_stack);
}

public sealed class FixedStackWorkload : Workloads.Workload
{
    public override void Configure(FunctionsCliBuilder builder) => builder.Services.AddSingleton<IProjectStack, FixedStack>();

    private sealed class FixedStack() : FixtureStack(new("comet", "native", "Comet", "Fixture stack"));
}

public sealed class SwappedStackWorkload(StackDescriptor descriptor) : Workloads.Workload
{
    public override void Configure(FunctionsCliBuilder builder)
    {
        string other = descriptor.Identifier == "comet" ? "lunar" : "comet";
        builder.Services.AddKeyedSingleton<IProjectStack>(descriptor.Identifier, new FixtureStack(descriptor));
        builder.Services.AddSingleton(sp => sp.GetRequiredKeyedService<IProjectStack>(other));
    }
}

internal class FixtureStack(StackDescriptor descriptor) : IProjectStack
{
    public StackDescriptor Descriptor { get; } = descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public IReadOnlyList<LanguageDescriptor> SupportedLanguages { get; } = [new("fixture", "Fixture")];

    public ValueTask<string?> GetInitTemplateAsync(ProjectInitContext context, CancellationToken cancellationToken = default)
        => new((string?)null);
}

/// <summary>
/// Test fixture whose <see cref="Workloads.Workload.Configure"/> throws, used
/// to verify the host isolates per-workload Configure failures with a warning
/// instead of bricking startup.
/// </summary>
public sealed class ThrowingWorkload : Workloads.Workload
{
    public override void Configure(FunctionsCliBuilder builder)
        => throw new InvalidOperationException("Boom from ThrowingWorkload.");
}

/// <summary>
/// Simulates a workload built against a newer CLI: Configure hits a member this CLI doesn't have.
/// </summary>
public sealed class BinaryMismatchWorkload : Workloads.Workload
{
    public override void Configure(FunctionsCliBuilder builder)
        => throw new MissingMethodException("Method not found: 'System.IO.TextWriter Azure.Functions.Cli.Common.IFunctionsReporter.get_Output()'.");
}

/// <summary>
/// Simulates a type-load failure in a single-file CLI, where the runtime gives the exception no message.
/// </summary>
public sealed class UnnamedTypeLoadWorkload : Workloads.Workload
{
    public override void Configure(FunctionsCliBuilder builder)
        => throw new TypeLoadException(string.Empty);
}

/// <summary>
/// Trivial workload-contributed command used by the host-startup smoke test.
/// Public because the loader instantiates it across the workload ALC
/// boundary; the test only asserts its presence on the root command tree.
/// </summary>
public sealed class HelloFromWorkloadCommand : FuncCommand
{
    public override string Name => "hello-from-workload";

    public override string Description => "Test command contributed by a fixture workload.";

    public override Task<int> ExecuteAsync(FuncCommandInvocationContext context, CancellationToken cancellationToken)
        => Task.FromResult(0);
}
