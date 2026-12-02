// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using System.Text.Json;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Templates.Engine;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;

namespace Azure.Functions.Cli.Templates.Constraints;

/// <summary>
/// Registers stack eligibility with the native template constraint manager.
/// </summary>
internal sealed class FuncStackConstraintFactory : ITemplateConstraintFactory
{
    public Guid Id { get; } = new("6f1f8a52-3c8e-4f0e-9a51-2a8f7d0c4b1e");

    public string Type => "func-stack";

    public Task<ITemplateConstraint> CreateTemplateConstraintAsync(
        IEngineEnvironmentSettings environmentSettings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environmentSettings);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<ITemplateConstraint>(new FuncStackConstraint(environmentSettings.Host));
    }
}

/// <summary>
/// Compares declared requirements with the resolved project facts.
/// </summary>
internal sealed class FuncStackConstraint(ITemplateEngineHost host) : ITemplateConstraint
{
    private readonly ITemplateEngineHost _host = host ?? throw new ArgumentNullException(nameof(host));

    public string Type => "func-stack";

    public string DisplayName => "Functions stack";

    public TemplateConstraintResult Evaluate(string? args)
    {
        string name;
        IReadOnlyDictionary<string, string> attributes;
        try
        {
            (name, attributes) = ReadRequirements(args);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return TemplateConstraintResult.CreateEvaluationFailure(this,
                $"Invalid '{Type}' constraint in the template configuration: {ex.Message}", "Report this to the template author.");
        }

        if (_host is not FuncTemplateEngineHost funcHost)
        {
            return TemplateConstraintResult.CreateEvaluationFailure(this,
                "The func-stack constraint requires the Azure Functions CLI template host.");
        }

        if (funcHost.Project is not { Stack: { } stack } project)
        {
            return TemplateConstraintResult.CreateEvaluationFailure(this,
                $"The template requires a '{name}' project, but the project stack is unknown.", "Run 'func init' first.");
        }

        if (!string.Equals(stack, name, StringComparison.OrdinalIgnoreCase))
        {
            return TemplateConstraintResult.CreateRestricted(this,
                $"The template requires a '{name}' project; this project uses '{stack}'.");
        }

        foreach ((string key, string expected) in attributes)
        {
            if (!project.Attributes.TryGetValue(key, out string? actual))
            {
                return TemplateConstraintResult.CreateEvaluationFailure(this,
                    $"The template requires attribute '{key}' = '{expected}', but the project does not declare it.",
                    $"If the project uses it, add \"{key}\": \"{expected}\" to the \"attributes\" object inside " +
                    "\"stack\" in .func/config.json.");
            }

            if (!string.Equals(actual, expected, StringComparison.Ordinal))
            {
                return TemplateConstraintResult.CreateRestricted(this,
                    $"The template requires attribute '{key}' = '{expected}'; this project has '{actual}'.");
            }
        }

        return TemplateConstraintResult.CreateAllowed(this);
    }

    private static (string Name, IReadOnlyDictionary<string, string> Attributes) ReadRequirements(string? args)
    {
        using var document = JsonDocument.Parse(args ?? "null");
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("'args' must be an object.");
        }

        string? name = null;
        IReadOnlyDictionary<string, string> attributes = ReadOnlyDictionary<string, string>.Empty;
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                throw new ArgumentException($"Argument '{property.Name}' is declared more than once.");
            }

            switch (property.Name)
            {
                case "name":
                    if (property.Value.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(property.Value.GetString()))
                    {
                        throw new ArgumentException("'name' must be a non-empty string.");
                    }

                    name = property.Value.GetString();
                    break;
                case "attributes":
                    attributes = StackAttributeRules.Read(property.Value, "template.json");
                    break;
                default:
                    throw new ArgumentException($"Unknown argument '{property.Name}'.");
            }
        }

        return (name ?? throw new ArgumentException("'name' is required."), attributes);
    }
}
