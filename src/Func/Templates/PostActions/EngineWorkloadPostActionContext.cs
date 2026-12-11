// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Edge.Template;
using EnginePostAction = Microsoft.TemplateEngine.Abstractions.IPostAction;

namespace Azure.Functions.Cli.Templates.PostActions;

/// <summary>
/// Projects an engine post action into the workload contract while retaining host-default lookup.
/// </summary>
internal sealed class EngineWorkloadPostActionContext(EnginePostActionContext context, IO.IFileSystem fileSystem, IFunctionsReporter reporter)
    : PostActionContext(
        CreateAction(context.Action),
        CreateOutputs(context.CreationResult, fileSystem ?? throw new ArgumentNullException(nameof(fileSystem))),
        CreateConfiguration(context.Environment),
        reporter ?? throw new ArgumentNullException(nameof(reporter)))
{
    private readonly ITemplateEngineHost _host = (context ?? throw new ArgumentNullException(nameof(context))).Environment.Host;

    /// <inheritdoc />
    public override bool TryGetHostParamDefault(string name, out string? value)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _host.TryGetHostParamDefault(name, out value);
    }

    private static PostAction CreateAction(EnginePostAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return new PostAction(
            action.ActionId,
            action.Args ?? new Dictionary<string, string>(),
            action.Description,
            action.ManualInstructions,
            action.ContinueOnError);
    }

    private static PostActionOutputs CreateOutputs(ITemplateCreationResult result, IO.IFileSystem fileSystem)
    {
        IO.IDirectory outputDirectory = fileSystem.GetDirectory(result.OutputBaseDirectory!);
        IO.IFile[] primaryOutputs = [.. result.CreationResult!.PrimaryOutputs.Select(output => outputDirectory.GetFile(output.Path))];
        var effects = (ICreationEffects2)result.CreationEffects!;
        TemplateFileChange[] fileChanges = effects.FileChanges?.Select(CreateFileChange).ToArray() ?? [];
        return new PostActionOutputs(outputDirectory, primaryOutputs, new TemplateFileChangeList(fileChanges));
    }

    private static TemplateFileChange CreateFileChange(IFileChange2 change)
    {
        string targetRelativePath = NormalizePath(change.TargetRelativePath);
        if (targetRelativePath.StartsWith("./", StringComparison.Ordinal))
        {
            targetRelativePath = targetRelativePath[2..];
        }

        return new TemplateFileChange(
            change.SourceRelativePath,
            targetRelativePath,
            change.ChangeKind switch
            {
                ChangeKind.Create => TemplateFileChangeKind.Create,
                ChangeKind.Delete => TemplateFileChangeKind.Delete,
                ChangeKind.Overwrite => TemplateFileChangeKind.Overwrite,
                ChangeKind.Change => TemplateFileChangeKind.Change,
                _ => throw new InvalidOperationException($"Unknown template file change kind '{change.ChangeKind}'."),
            });
    }

    private static string NormalizePath(string path) => path.Replace(Path.DirectorySeparatorChar, '/');

    private static IConfiguration CreateConfiguration(IEngineEnvironmentSettings engine)
    {
        Dictionary<string, string?> values = [with(StringComparer.OrdinalIgnoreCase)];
        foreach ((string name, string value) in engine.Environment.GetEnvironmentVariables())
        {
            values[name.Replace("__", ConfigurationPath.KeyDelimiter, StringComparison.Ordinal)] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }
}
