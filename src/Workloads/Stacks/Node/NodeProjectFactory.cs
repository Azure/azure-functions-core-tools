// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using static Azure.Functions.Cli.Projects.ProjectCreationResults;

namespace Azure.Functions.Cli.Workloads.Node;

/// <summary>
/// Creates Node Functions projects from Node-specific fingerprints.
/// </summary>
internal sealed class NodeProjectFactory(NodeProjectStack stack, INpmCliRunner npmCli) : IFunctionsProjectFactory
{
    private readonly NodeProjectStack _stack = stack ?? throw new ArgumentNullException(nameof(stack));
    private readonly INpmCliRunner _npmCli = npmCli ?? throw new ArgumentNullException(nameof(npmCli));

    private const string FunctionsPackage = "@azure/functions";

    private static readonly string[] _sourceFilePatterns = ["*.js", "*.mjs", "*.cjs", "*.ts"];

    public Task<ProjectCreationResult> TryCreateProjectAsync(
        ProjectCreationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        IDirectory workingDirectory = context.WorkingDirectory;
        if (!workingDirectory.Exists)
        {
            return Task.FromResult(NotCreated("directory does not exist"));
        }

        (string? reason, LanguageDescriptor language) = Fingerprint(workingDirectory);
        if (reason is null)
        {
            return Task.FromResult(NotCreated("no Node project fingerprint found"));
        }

        FunctionsProject project = new NodeFunctionsProject(context.WorkingDirectory, _stack, language, _npmCli);
        return Task.FromResult(Created(project, reason));
    }

    // Language defaults to JavaScript so a Node directory with only package.json
    // (no .ts files) still classifies cleanly.
    private static (string? Reason, LanguageDescriptor Language) Fingerprint(IDirectory workingDirectory)
    {
        bool hasTsConfig = workingDirectory.GetFile("tsconfig.json").Exists;
        bool hasTopLevelTs = hasTsConfig
            || workingDirectory.EnumerateFiles("*.ts").Any();
        LanguageDescriptor language = hasTopLevelTs ? NodeProjectStack.TypeScript : NodeProjectStack.JavaScript;

        IFile packageJson = workingDirectory.GetFile("package.json");
        if (packageJson.Exists)
        {
            string reason = DeclaresFunctionsPackage(packageJson)
                ? "package.json declares @azure/functions"
                : "found package.json";
            return (reason, language);
        }

        if (hasTsConfig)
        {
            return ("found tsconfig.json", language);
        }

        foreach (string pattern in _sourceFilePatterns)
        {
            if (workingDirectory.EnumerateFiles(pattern).Any())
            {
                return ($"found {pattern} file", language);
            }
        }

        return (null, language);
    }

    private static bool DeclaresFunctionsPackage(IFile packageJson)
    {
        // Parse just enough of package.json to spot @azure/functions in
        // dependencies or devDependencies. Malformed JSON falls through
        // to the weaker "found package.json" signal rather than throwing.
        try
        {
            using Stream stream = packageJson.Open(new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
            });
            using var doc = JsonDocument.Parse(stream);

            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            return HasFunctionsDependency(doc.RootElement, "dependencies")
                || HasFunctionsDependency(doc.RootElement, "devDependencies");
        }
        catch (JsonException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static bool HasFunctionsDependency(JsonElement root, string sectionName)
    {
        return root.TryGetProperty(sectionName, out JsonElement section)
            && section.ValueKind == JsonValueKind.Object
            && section.TryGetProperty(FunctionsPackage, out _);
    }
}
