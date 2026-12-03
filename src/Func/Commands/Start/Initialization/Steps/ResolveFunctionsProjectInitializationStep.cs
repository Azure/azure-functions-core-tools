// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Commands.Start.Initialization;

/// <summary>
/// Resolves the Functions project.
/// </summary>
internal sealed class ResolveFunctionsProjectInitializationStep(
    IFunctionsProjectResolver projectResolver, IProjectStackConfiguration configuration) : FuncStartInitializationStep
{
    public const string StepId = "resolve_project";

    private readonly IFunctionsProjectResolver _projectResolver = projectResolver
        ?? throw new ArgumentNullException(nameof(projectResolver));
    private readonly IProjectStackConfiguration _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));

    public override string Id => StepId;

    public override string Title => "Resolve project";

    public override async Task<StartInitializationStepResult> ExecuteAsync(StartInitializationStepContext context, CancellationToken cancellationToken)
    {
        var projectResolutionContext = new ProjectResolutionContext(context.Options.WorkingDirectory);
        ProjectResolutionResult resolution = await _projectResolver.ResolveProjectAsync(projectResolutionContext, cancellationToken);

        FunctionsProject project = resolution switch
        {
            ProjectResolutionResult.Resolved resolved => resolved.Project,
            ProjectResolutionResult.NotResolved notResolved => throw new GracefulException(notResolved.Message, isUserError: true),
        };

        context.State.Project = project;

        if (_configuration.Read(context.Options.WorkingDirectory.Info).AttributesReadError is { } error)
        {
            await context.ReportLogAsync(error, FunctionsReportSeverity.Warning, cancellationToken);
        }

        return StartInitializationStepResult.Completed(project.Stack.Descriptor.DisplayName);
    }
}
