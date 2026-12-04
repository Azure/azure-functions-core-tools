// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Console.Theme;
using Azure.Functions.Cli.Templates.Engine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.PhysicalFileSystem;
using Microsoft.TemplateEngine.Edge.Template;

namespace Azure.Functions.Cli.TestHelpers.Templates;

/// <summary>
/// Hosts the func template engine over a templates directory with isolated settings and output.
/// </summary>
/// <remarks>
/// Templates are surfaced through the same workload template provider used in production, so they are discovered
/// without being installed into the engine.
/// </remarks>
public sealed class TemplateTestHost : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly Templater _templater;
    private readonly bool _usePhysicalFileSystem;

    /// <summary>
    /// Initializes a new instance of the <see cref="TemplateTestHost"/> class.
    /// </summary>
    /// <param name="templatesDirectory">The directory containing the template folders to expose.</param>
    /// <param name="usePhysicalFileSystem">Use disk for tests that run an external process against generated files.</param>
    public TemplateTestHost(string templatesDirectory, bool usePhysicalFileSystem = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(templatesDirectory);
        if (!Directory.Exists(templatesDirectory))
        {
            throw new DirectoryNotFoundException($"Templates directory '{templatesDirectory}' does not exist.");
        }

        Root = Path.Combine(Path.GetTempPath(), "func-template-tests-" + Guid.NewGuid().ToString("N"));
        OutputDirectory = Path.Combine(Root, "output");
        _usePhysicalFileSystem = usePhysicalFileSystem;
        using FuncTemplateEngineHost host = new(new TemplateEngineContext(WorkingDirectory.FromExplicit(Root)), []);
        if (!usePhysicalFileSystem)
        {
            host.VirtualizeDirectory(Root);
        }

        FileSystem = host.FileSystem;
        TemplatesDirectory = usePhysicalFileSystem ? Path.GetFullPath(templatesDirectory) : Path.Combine(Root, "templates");
        if (!usePhysicalFileSystem)
        {
            CopyTemplates(templatesDirectory, TemplatesDirectory);
        }

        FileSystem.CreateDirectory(OutputDirectory);

        WorkloadTemplateRoot root = new(
            TemplatesDirectory, "Azure.Functions.Cli.TestTemplates", "1.0.0", DateTime.UtcNow);

        ServiceCollection services = new();
        services
            .AddSingleton(new CliConfigurationPathsOptions(Path.Combine(Root, "home")))
            .AddSingleton<IInteractionService>(new SpectreInteractionService(new DefaultTheme()))
            .AddSingleton<IWorkloadTemplateSource>(new FixedTemplateSource(root))
            .AddTemplating();
        if (!usePhysicalFileSystem)
        {
            services.AddSingleton<ITemplaterFactory>(provider =>
                new VirtualizedTemplaterFactory(
                    provider.GetRequiredService<CliConfigurationPathsOptions>(),
                    provider.GetRequiredService<IFuncTemplateComponentProvider>(),
                    FileSystem));
        }

        _services = services.BuildServiceProvider();

        TemplateEngineContext context = new(WorkingDirectory.FromExplicit(OutputDirectory));
        _templater = _services.GetRequiredService<ITemplaterFactory>().Create(context);
    }

    /// <summary>
    /// Gets the root holding the engine settings, template copy, and generated output.
    /// </summary>
    public string Root { get; }

    /// <summary>
    /// Gets the default directory templates are generated into.
    /// </summary>
    public string OutputDirectory { get; }

    /// <summary>
    /// Gets the template directory exposed to the engine.
    /// </summary>
    public string TemplatesDirectory { get; }

    /// <summary>
    /// Gets the filesystem used by the template engine.
    /// </summary>
    public IPhysicalFileSystem FileSystem { get; }

    /// <summary>
    /// Gets the single template with <paramref name="shortName"/>, optionally narrowed to a <c>language</c> tag.
    /// </summary>
    /// <param name="shortName">The template short name.</param>
    /// <param name="language">The <c>language</c> tag to match, or <see langword="null"/> to match any language.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The matching template.</returns>
    /// <exception cref="InvalidOperationException">No template, or more than one, matches.</exception>
    public async Task<ITemplateInfo> GetTemplateAsync(string shortName, string? language = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shortName);

        TemplateResolutionResult result = await _templater.ListAsync(cancellationToken);
        return result.Templates.Single(template => template.ShortNameList.Contains(shortName)
            && (language is null || (template.TagsCollection.TryGetValue("language", out string? tag) && tag == language)));
    }

    /// <summary>
    /// Generates <paramref name="template"/> with the given name and parameters.
    /// </summary>
    /// <param name="template">The template to generate.</param>
    /// <param name="name">The name passed to the template, also used as the fallback name.</param>
    /// <param name="parameters">The template parameter values.</param>
    /// <param name="outputDirectory">The output directory; defaults to <see cref="OutputDirectory"/>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The template creation result.</returns>
    public Task<ITemplateCreationResult> InstantiateAsync(
        ITemplateInfo template,
        string name,
        IReadOnlyDictionary<string, string?>? parameters = null,
        string? outputDirectory = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        TemplateCreator creator = new(_templater.Settings);
        return creator.InstantiateAsync(
            template,
            name,
            name,
            outputDirectory ?? OutputDirectory,
            parameters ?? new Dictionary<string, string?>(),
            cancellationToken: cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _templater.Dispose();
        await _services.DisposeAsync();
        if (!_usePhysicalFileSystem)
        {
            return;
        }

        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup; a leftover temp directory doesn't affect test results.
        }
    }

    private void CopyTemplates(string source, string destination)
    {
        FileSystem.CreateDirectory(destination);
        foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            FileSystem.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            using Stream input = File.OpenRead(file);
            using Stream output = FileSystem.CreateFile(target);
            input.CopyTo(output);
        }
    }

    private sealed class FixedTemplateSource(WorkloadTemplateRoot root) : IWorkloadTemplateSource
    {
        public Task<IReadOnlyList<WorkloadTemplateRoot>> GetRootsAsync(CancellationToken cancellation = default)
            => Task.FromResult<IReadOnlyList<WorkloadTemplateRoot>>([root]);
    }
}
