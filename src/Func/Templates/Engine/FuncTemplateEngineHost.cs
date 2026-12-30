// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.PhysicalFileSystem;
using Microsoft.TemplateEngine.Edge;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Template engine host that exposes one command's <see cref="TemplateEngineContext"/> as host parameters and
/// refuses overwrites that the command did not force.
/// </summary>
/// <param name="context">The template engine context for the current command.</param>
/// <param name="components">The template components to expose to the engine.</param>
/// <param name="fileSystem">The template engine physical file system.</param>
/// <param name="version">The CLI version reported to the template engine.</param>
internal class FuncTemplateEngineHost(
    TemplateEngineContext context, IReadOnlyList<ICoreTemplateComponent> components, IPhysicalFileSystem fileSystem,
    string? version = null)
    : DefaultTemplateEngineHost(Identifier, version ?? CliVersion, CreateDefaults(context), Pairs(components)), ITemplateEngineHost
{
    /// <summary>
    /// Keep the template host identifier independent of the executable name.
    /// Existing templates use it for <c>func.host.json</c> and <c>HostIdentifier</c> conditions.
    /// </summary>
    internal const string Identifier = "func";

    private const string WorkingDirectoryParameter = "WorkingDirectory";

    private readonly TemplateEngineContext _context = context ?? throw new ArgumentNullException(nameof(context));
    private readonly IPhysicalFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    private FunctionNameCapture? _functionNameCapture;

    // TODO: VirtualizeDirectory replaces the base host's FileSystem, but this implementation keeps returning _fileSystem.
    IPhysicalFileSystem ITemplateEngineHost.FileSystem => _fileSystem;

    /// <summary>
    /// The CLI version, reported to <c>Microsoft.TemplateEngine</c> as the host version.
    /// </summary>
    internal static string CliVersion => AssemblyCliVersionProvider.Instance.Version;

    internal FunctionNameCapture CaptureFunctionName()
    {
        FunctionNameCapture capture = new(this);
        if (Interlocked.CompareExchange(ref _functionNameCapture, capture, null) is not null)
        {
            throw new InvalidOperationException("The template engine host already has an active item creation.");
        }

        return capture;
    }

    internal void ReportFunctionName(FunctionNameEvaluation evaluation)
    {
        // The engine reduces macro exceptions to a general creation status.
        if (_functionNameCapture is { } capture)
        {
            capture.Evaluation = evaluation;
        }
    }

    /// <inheritdoc />
    public override bool TryGetHostParamDefault(string paramName, out string? value)
    {
        // The base host answers WorkingDirectory with the process current directory before it consults defaults.
        if (string.Equals(paramName, WorkingDirectoryParameter, StringComparison.Ordinal))
        {
            value = DirectoryValue(_context.CommandDirectory);
            return true;
        }

        return base.TryGetHostParamDefault(paramName, out value);
    }

    /// <summary>
    /// Refuses to overwrite existing files. The engine asks only when creation runs without force, and a refusal
    /// makes it return
    /// <see cref="Microsoft.TemplateEngine.Edge.Template.CreationResultStatus.DestructiveChangesDetected"/>
    /// before it writes anything.
    /// </summary>
    /// <remarks>
    /// <see cref="DefaultTemplateEngineHost"/> approves every overwrite, so a file that appears after a dry run would
    /// otherwise be replaced. Its implementation is explicit, so this host re-implements the interface.
    /// </remarks>
    bool ITemplateEngineHost.OnPotentiallyDestructiveChangesDetected(
        IReadOnlyList<IFileChange> changes, IReadOnlyList<IFileChange> destructiveChanges) => false;

    private static Dictionary<string, string> CreateDefaults(TemplateEngineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Attribute names are case-insensitive, so these defaults match parameter names ignoring case.
        Dictionary<string, string> defaults = [with(StringComparer.OrdinalIgnoreCase)];

        if (context.EvaluateInstalledStacks)
        {
            defaults[FuncTemplateEngineHostParameters.StackEvaluationMode] = FuncTemplateEngineHostParameters.InstalledStacksMode;
        }

        if (context.Project is { } project)
        {
            defaults[FuncTemplateEngineHostParameters.ProjectRoot] = DirectoryValue(project.RootDirectory);
            if (project.Stack is not null)
            {
                defaults[FuncTemplateEngineHostParameters.Stack] = project.Stack;
            }

            if (project.Language is not null)
            {
                defaults[FuncTemplateEngineHostParameters.Language] = project.Language;
            }

            foreach ((string name, string value) in project.Attributes)
            {
                defaults[FuncTemplateEngineHostParameters.StackAttribute(name)] = value;
            }
        }

        if (context.Bundle is { } bundle)
        {
            defaults[FuncTemplateEngineHostParameters.BundleId] = bundle.Id;
            defaults[FuncTemplateEngineHostParameters.BundleVersion] = bundle.Version;
        }

        return defaults;
    }

    /// <summary>
    /// Pairs each component's interface type with its instance, the form the engine registers built-in components in.
    /// </summary>
    private static List<(Type InterfaceType, IIdentifiedComponent Instance)> Pairs(
        IReadOnlyList<ICoreTemplateComponent> components)
    {
        ArgumentNullException.ThrowIfNull(components);
        return [.. components.Select(component => (component.InterfaceType, component.Instance))];
    }

    // Trim so the value doesn't depend on whether the user typed a trailing separator.
    private static string DirectoryValue(WorkingDirectory directory) => Path.TrimEndingDirectorySeparator(directory.Info.FullName);

    internal sealed class FunctionNameCapture(FuncTemplateEngineHost owner) : IDisposable
    {
        internal FunctionNameEvaluation? Evaluation { get; set; }

        public void Dispose() => Interlocked.CompareExchange(ref owner._functionNameCapture, null, this);
    }
}
