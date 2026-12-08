// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Templates.PostActions;

namespace Azure.Functions.Cli.Workloads.Python;

/// <summary>
/// Reads function_app.py and prints registration instructions for the generated blueprint without changing the app.
/// </summary>
/// <remarks>
/// Recognizes the v5 discovery loop and direct module registrations. Other Python loaders may also register the blueprint.
/// </remarks>
internal partial class PythonRegisterFunctionPostActionProcessor(PythonProjectStack stack) : IPostActionProcessor
{
    internal static readonly Guid ActionId = new("98F25062-4FA8-443A-9D81-BAB23C31F0BA");

    private const string EntryPoint = "function_app.py";

    private const string DiscoveryLoop = """
        for module_path in sorted((Path(__file__).parent / "functions").glob("function_*.py")):
            module = import_module(f"functions.{module_path.stem}")
            app.register_functions(module.bp)
        """;

    private readonly PythonProjectStack _stack = stack ?? throw new ArgumentNullException(nameof(stack));

    /// <inheritdoc />
    public Guid Id => ActionId;

    /// <inheritdoc />
    public bool CanProcess(PostActionSelectionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return string.Equals(context.Stack, _stack.Descriptor.Identifier, StringComparison.OrdinalIgnoreCase)
            && _stack.SupportedLanguages.Any(language => language.IsMatch(context.Language));
    }

    /// <inheritdoc />
    public async Task<bool> ProcessAsync(PostActionContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        string source;
        string? readError = null;
        try
        {
            source = await ReadEntryPointAsync(Path.Combine(context.OutputBasePath, EntryPoint), cancellationToken);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            source = string.Empty;
            readError = $"Could not read {EntryPoint}: {ex.Message}{Environment.NewLine}";
        }

        if (source.ReplaceLineEndings("\n").Contains(DiscoveryLoop.ReplaceLineEndings("\n"), StringComparison.Ordinal))
        {
            return true;
        }

        foreach (string output in context.PrimaryOutputs)
        {
            Match match = ModulePathRegex().Match(output);
            if (!match.Success)
            {
                continue;
            }

            string module = match.Groups["module"].Value;
            if (DirectRegistrationRegex().Matches(source).Any(call => call.Groups["module"].Value == module))
            {
                continue;
            }

            string hint = $"{readError}If your app doesn't already register {output}, add these lines to {EntryPoint} after creating app:"
                + $"{Environment.NewLine}from functions import {module}{Environment.NewLine}app.register_functions({module}.bp)";
            context.Reporter.WriteLog(hint, FunctionsReportSeverity.Warning);
        }

        return true;
    }

    internal virtual Task<string> ReadEntryPointAsync(string path, CancellationToken cancellationToken) => File.ReadAllTextAsync(path, cancellationToken);

    [GeneratedRegex(@"^functions/(?<module>function_\w+)\.py$")]
    private static partial Regex ModulePathRegex();

    [GeneratedRegex(@"^[ \t]*app\.register_functions\(\s*(?:functions\.)?(?<module>function_\w+)\.bp\s*\)", RegexOptions.Multiline)]
    private static partial Regex DirectRegistrationRegex();
}
