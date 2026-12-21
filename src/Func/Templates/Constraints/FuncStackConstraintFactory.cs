// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using System.Text.Json;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;

namespace Azure.Functions.Cli.Templates.Constraints;

/// <summary>
/// Registers stack eligibility with the native template constraint manager.
/// </summary>
internal sealed class FuncStackConstraintFactory(Lazy<InstalledProjectStackCatalog> stacks) : ITemplateConstraintFactory
{
    private readonly Lazy<InstalledProjectStackCatalog> _stacks = stacks ?? throw new ArgumentNullException(nameof(stacks));

    public Guid Id { get; } = new("6f1f8a52-3c8e-4f0e-9a51-2a8f7d0c4b1e");

    public string Type => "func-stack";

    public Task<ITemplateConstraint> CreateTemplateConstraintAsync(
        IEngineEnvironmentSettings environmentSettings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environmentSettings);
        cancellationToken.ThrowIfCancellationRequested();

        // Listing evaluates against installed stacks; resolve the catalog only then so other operations don't materialize stacks.
        ITemplateEngineHost host = environmentSettings.Host;
        FuncStackConstraint constraint = host.TryGetHostParamDefault(FuncTemplateEngineHostParameters.StackEvaluationMode, out string? mode)
            && string.Equals(mode, FuncTemplateEngineHostParameters.InstalledStacksMode, StringComparison.Ordinal)
                ? new InstalledFuncStackConstraint(_stacks.Value)
                : new ProjectFuncStackConstraint(host);
        return Task.FromResult<ITemplateConstraint>(constraint);
    }
}

/// <summary>
/// Validates a <c>func-stack</c> declaration and delegates the eligibility decision to the evaluation mode.
/// </summary>
internal abstract class FuncStackConstraint : ITemplateConstraint
{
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

        return Evaluate(name, attributes);
    }

    protected abstract TemplateConstraintResult Evaluate(string name, IReadOnlyDictionary<string, string> attributes);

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

/// <summary>
/// Compares declared requirements with the resolved project stack and attributes.
/// </summary>
internal sealed class ProjectFuncStackConstraint(ITemplateEngineHost host) : FuncStackConstraint
{
    private readonly ITemplateEngineHost _host = host ?? throw new ArgumentNullException(nameof(host));

    protected override TemplateConstraintResult Evaluate(string name, IReadOnlyDictionary<string, string> attributes)
    {
        if (!_host.TryGetHostParamDefault(FuncTemplateEngineHostParameters.Stack, out string? stack)
            || string.IsNullOrEmpty(stack))
        {
            return TemplateConstraintResult.CreateEvaluationFailure(this,
                $"The template requires a '{name}' project, but the project stack is unknown.", $"Run '{Constants.CliName} new app' first.");
        }

        if (!string.Equals(stack, name, StringComparison.OrdinalIgnoreCase))
        {
            return TemplateConstraintResult.CreateRestricted(this,
                $"The template requires a '{name}' project; this project uses '{stack}'.");
        }

        foreach ((string key, string expected) in attributes)
        {
            if (!_host.TryGetHostParamDefault(FuncTemplateEngineHostParameters.StackAttribute(key), out string? actual)
                || actual is null)
            {
                return TemplateConstraintResult.CreateEvaluationFailure(this,
                    $"The template requires attribute '{key}' = '{expected}', but the stack could not detect it in the project.",
                    "Verify the project files and installed stack workload, or choose a compatible template.");
            }

            if (!string.Equals(actual, expected, StringComparison.Ordinal))
            {
                return TemplateConstraintResult.CreateRestricted(this,
                    $"The template requires attribute '{key}' = '{expected}'; this project has '{actual}'.");
            }
        }

        return TemplateConstraintResult.CreateAllowed(this);
    }
}

/// <summary>
/// Allows a template when its required stack is installed, ignoring project facts and attribute requirements.
/// </summary>
internal sealed class InstalledFuncStackConstraint(InstalledProjectStackCatalog stacks) : FuncStackConstraint
{
    private readonly InstalledProjectStackCatalog _stacks = stacks ?? throw new ArgumentNullException(nameof(stacks));

    protected override TemplateConstraintResult Evaluate(string name, IReadOnlyDictionary<string, string> attributes)
    {
        return _stacks.Stacks.Any(installed => string.Equals(installed.Descriptor.Identifier, name, StringComparison.OrdinalIgnoreCase))
            ? TemplateConstraintResult.CreateAllowed(this)
            : TemplateConstraintResult.CreateRestricted(this, $"The template requires the '{name}' stack to be installed.");
    }
}
