// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.PostActions;

namespace Azure.Functions.Cli.Workloads.Python.Templates.AddReference;

internal sealed class PythonAddReferencePostActionProcessor : AddReferencePostAction<PostActionReference>
{
    private readonly PythonProjectStack _stack;
    private readonly PythonDependencyManifestTargets _targets;
    private readonly IPythonDependencyManifestEditor _editor;

    public PythonAddReferencePostActionProcessor(
        PythonProjectStack stack, PythonDependencyManifestTargets targets, IPythonDependencyManifestEditor editor)
    {
        _stack = stack ?? throw new ArgumentNullException(nameof(stack));
        _targets = targets ?? throw new ArgumentNullException(nameof(targets));
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        RegisterReferenceHandlers(("package", AddPackageAsync));
    }

    public override bool CanProcess(PostActionSelectionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.IsCompatibleWith(_stack);
    }

    protected override bool TryGetReference(
        PostActionContext context, string referenceType, string referenceValue, [NotNullWhen(true)] out PostActionReference? reference)
    {
        if (!base.TryGetReference(context, referenceType, referenceValue, out reference))
        {
            return false;
        }

        if (!referenceType.Equals("package", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string? version = null;
        foreach ((string key, string value) in context.Action.Args)
        {
            switch (key)
            {
                case "version":
                    version = value;
                    break;
                case "reference":
                case "referenceType":
                case "targetFiles":
                    break;
                default:
                    return Report(context, "Python add-reference only supports the 'reference', 'referenceType', 'version', and 'targetFiles' arguments.");
            }
        }

        if (!PythonPackageReference.TryCreate(referenceValue, version, out PythonPackageReference? package))
        {
            return Report(
                context,
                "Python add-reference requires a package name and an optional public Python version or constraint, such as '>=1,<2'.");
        }

        reference = reference with { Reference = package.Name, Version = package.Specifier };
        return true;
    }

    protected override bool TryFindTargets(PostActionContext context, out IReadOnlyList<string> targets)
    {
        targets = [];
        try
        {
            targets = [_targets.Discover(context.Outputs.BasePath).FullName];
            return true;
        }
        catch (Exception ex) when (IsManifestError(ex))
        {
            return ReportTargetError(context, context.Outputs.BasePath, ex);
        }
    }

    private async Task<bool> AddPackageAsync(
        PostActionContext context, string targetPath, PostActionReference reference, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            IFile target = _targets.Select(context.Outputs.BasePath, targetPath);
            await _editor.AddReferenceAsync(context.Outputs.BasePath, target, new(reference.Reference, reference.Version!), cancellationToken);
            return true;
        }
        catch (Exception ex) when (IsManifestError(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ReportTargetError(context, targetPath, ex);
        }
    }

    private static bool IsManifestError(Exception ex) =>
        ex is PythonDependencyManifestException or PythonManifestReadException or ProjectAttributeResolutionException
            or IOException or UnauthorizedAccessException;

    private static bool ReportTargetError(PostActionContext context, string targetPath, Exception ex) =>
        Report(context, $"Could not add a Python package reference to '{targetPath}'. {ex.Message} Fix the manifest or add the dependency manually.");

    private static bool Report(PostActionContext context, string message)
    {
        context.Reporter.WriteLog(message, FunctionsReportSeverity.Error);
        return false;
    }
}
