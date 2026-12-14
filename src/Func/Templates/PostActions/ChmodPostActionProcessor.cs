// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

// Ported from dotnet/sdk (MIT, .NET Foundation): src/Cli/Microsoft.TemplateEngine.Cli/PostActionProcessors/ChmodPostActionProcessor.cs.

using System.ComponentModel;
using System.Text.Json;
using Azure.Functions.Cli.Common.Processes;
using Azure.Functions.Cli.Console;

namespace Azure.Functions.Cli.Templates.PostActions;

/// <summary>
/// Applies file permissions requested by a template. Each argument name is a chmod mode and each value is a file
/// expression, or a JSON array of them, relative to the output directory.
/// </summary>
/// <remarks>
/// Like <c>dotnet new</c>, each entry runs as <c>/bin/sh -c "chmod {mode} {file}"</c> so the shell handles word
/// splitting and wildcard expansion. Succeeds without changes on Windows.
/// </remarks>
internal sealed class ChmodPostActionProcessor(
    IPlatform platform, IProcessRunner processRunner, IInteractionService interaction)
    : ICorePostActionProcessor
{
    internal static readonly Guid ActionProcessorId = new("cb9a6cf3-4f5c-4860-b9d2-03a574959774");

    private static readonly TimeSpan _timeout = TimeSpan.FromMinutes(1);

    private readonly IPlatform _platform = platform ?? throw new ArgumentNullException(nameof(platform));
    private readonly IProcessRunner _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
    private readonly IInteractionService _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));

    /// <inheritdoc />
    public Guid Id => ActionProcessorId;

    /// <inheritdoc />
    public async Task<bool> ProcessAsync(EnginePostActionContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        if (_platform.IsWindows || context.Action.Args is not { Count: > 0 } args)
        {
            return true;
        }

        bool allSucceeded = true;
        foreach ((string mode, string value) in args)
        {
            foreach (string file in ParseValues(value))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string? error = await RunChmodAsync(mode, file, context.CreationResult.OutputBaseDirectory!, cancellationToken);
                if (error is not null)
                {
                    _interaction.WriteError($"Unable to apply permissions {mode} to \"{file}\". {error}");
                    allSucceeded = false;
                }
            }
        }

        return allSucceeded;
    }

    private static IEnumerable<string> ParseValues(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind == JsonValueKind.Array)
            {
                return [.. document.RootElement.EnumerateArray().Select(element =>
                    element.ValueKind == JsonValueKind.String ? element.GetString()! : element.GetRawText())];
            }
        }
        catch (JsonException)
        {
            // Values that aren't JSON arrays are a single file expression, matching the upstream processor.
        }

        return [value];
    }

    private async Task<string?> RunChmodAsync(
        string mode, string file, string outputBasePath, CancellationToken cancellationToken)
    {
        ProcessRunRequest request = new("/bin/sh", ["-c", $"chmod {mode} {file}"], outputBasePath, _timeout);
        ProcessOutcome outcome;
        try
        {
            outcome = await _processRunner.RunAsync(request, cancellationToken);
        }
        catch (Win32Exception ex)
        {
            return ex.Message;
        }

        if (outcome.ExecutableNotFound)
        {
            return "/bin/sh was not found.";
        }

        if (outcome.TimedOut)
        {
            return "chmod timed out.";
        }

        if (outcome.ExitCode != 0)
        {
            return string.IsNullOrWhiteSpace(outcome.StandardError)
                ? $"chmod exited with code {outcome.ExitCode}."
                : outcome.StandardError.Trim();
        }

        return null;
    }
}
