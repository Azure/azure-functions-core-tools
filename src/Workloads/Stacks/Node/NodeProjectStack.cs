// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.Node;

internal partial class NodeProjectStack(StackDescriptor descriptor) : IProjectStack
{
    internal static LanguageDescriptor JavaScript { get; } = new("javascript", "JavaScript", "js");
    internal static LanguageDescriptor TypeScript { get; } = new("typescript", "TypeScript", "ts");

    public StackDescriptor Descriptor { get; } = descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public IReadOnlyList<LanguageDescriptor> SupportedLanguages { get; } = [JavaScript, TypeScript];

    public virtual async ValueTask<IEnumerable<KeyValuePair<string, string>>> ReadProjectAttributesAsync(
        IDirectory projectDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        IFile package = projectDirectory.GetFile("package.json");
        string packagePath = package.FullName;
        Stream stream;
        try
        {
            stream = package.Open(new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
            });
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // A project without package metadata has no detectable model yet.
            return ReadOnlyDictionary<string, string>.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw ReadFailure(packagePath, ex);
        }

        await using (stream)
        {
            JsonDocument document;
            try
            {
                document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                throw ReadFailure(packagePath, ex);
            }

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw ReadFailure(packagePath, new JsonException("The project's package.json must contain an object."));
                }

                string? model = null;
                string[] sections = ["dependencies", "devDependencies", "optionalDependencies"];
                foreach (string section in sections)
                {
                    if (!document.RootElement.TryGetProperty(section, out JsonElement dependencies)
                        || dependencies.ValueKind != JsonValueKind.Object
                        || !dependencies.TryGetProperty("@azure/functions", out JsonElement dependency))
                    {
                        continue;
                    }

                    Match match = dependency.ValueKind == JsonValueKind.String
                        ? ModelVersion().Match(dependency.GetString()!.Trim()) : Match.Empty;
                    if (!match.Success || (model is not null && model != match.Groups["model"].Value))
                    {
                        return ReadOnlyDictionary<string, string>.Empty;
                    }

                    model = match.Groups["model"].Value;
                }

                return model is null ? ReadOnlyDictionary<string, string>.Empty
                    : new ReadOnlyDictionary<string, string>(new Dictionary<string, string> { ["programmingModel"] = $"v{model}" });
            }
        }

        static ProjectAttributeResolutionException ReadFailure(string path, Exception ex)
            => new($"Couldn't read '{path}': {ex.Message}", ex);
    }
    // Complex ranges and non-registry references cannot establish a single programming model.
    [GeneratedRegex(@"^[~^]?v?(?<model>[34])(?:\.(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*|[xX*]))?|\.[xX*])?$",
        RegexOptions.CultureInvariant)]
    private static partial Regex ModelVersion();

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
            ProjectInitOperation.Create => new(context.Language == JavaScript
                ? "Azure.Functions.Cli.Node.Project.JavaScript" : "Azure.Functions.Cli.Node.Project.TypeScript"),
            ProjectInitOperation.Adopt => new((string?)null),
            _ => throw new ArgumentException("The init operation is not supported.", nameof(context)),
        };
    }
}
