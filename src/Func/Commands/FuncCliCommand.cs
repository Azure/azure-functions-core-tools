// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Commands;

/// <summary>
/// Base class for all Azure Functions CLI commands. Commands inherit from System.CommandLine.Command
/// and implement ExecuteAsync for their business logic. Follows the Aspire CLI pattern
/// where the command IS the System.CommandLine Command (no separate definition + handler).
///
/// Commands that operate on a project directory should call <see cref="AddPathArgument"/>
/// in their constructor and read the resolved <c>WorkingDirectory</c> via
/// <c>parseResult.GetValue(PathArgument)</c>. The location must be threaded explicitly
/// to the rest of the command — the process cwd is not mutated.
/// </summary>
internal abstract class FuncCliCommand : Command
{
    private readonly Dictionary<Option, StackDescriptor?> _stackOptionHelp = [];

    /// <summary>
    /// Strongly-typed path argument for commands that operate on a project
    /// directory. Created per command instance via <see cref="AddPathArgument"/>
    /// so each command owns its own argument graph (matching the broader
    /// instance-options pattern), and binds directly to
    /// <see cref="Common.WorkingDirectory"/>; see <see cref="PathArgument"/>.
    /// </summary>
    public PathArgument? PathArgument { get; private set; }

    protected FuncCliCommand(string name, string description) : base(name, description)
    {
        SetAction(ExecuteAsync);
    }

    /// <summary>
    /// Optional one-line tip appended to <c>--help</c> output as a "Tips"
    /// section. Use for cross-command discovery (e.g. pointing <c>azfunc new app</c>
    /// at <c>azfunc workload search</c>). Return <see langword="null"/> to omit
    /// the section.
    /// </summary>
    protected virtual string? HelpFooterHint => null;

    internal string? GetHelpFooterHint() => HelpFooterHint;

    internal virtual void ValidateParseResult(ParseResult parseResult, IReadOnlyList<string> originalTokens)
    {
    }

    internal virtual bool WritesJsonOutput(ParseResult parseResult) => false;

    internal virtual bool ReservesStandardOutput(ParseResult parseResult) => WritesJsonOutput(parseResult);

    internal virtual bool SuppressParseErrorHelp(ParseResult parseResult) => ReservesStandardOutput(parseResult);

    internal virtual bool SuppressAdvisories(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);
        return WritesJsonOutput(parseResult);
    }

    /// <summary>
    /// Returns whether this invocation needs installed workloads loaded. Commands that never use workload services
    /// opt out so they avoid workload admission and run on a read-only or busy workload home.
    /// </summary>
    internal virtual WorkloadRequirement GetWorkloadRequirement(ParseResult parseResult) => WorkloadRequirement.Required;

    /// <summary>
    /// Returns whether this invocation stops itself on Ctrl+C or SIGTERM through its cancellation token. When true, the
    /// CLI waits for the command's own cleanup instead of System.CommandLine forcing exit code 130 after two seconds,
    /// which ends the process before child processes are stopped. A second Ctrl+C still forces the exit; on Windows, the
    /// host and managed Azurite run in kill-on-close jobs, so they stop with it.
    /// </summary>
    internal virtual bool OwnsProcessTermination(ParseResult parseResult) => false;

    /// <summary>
    /// Returns the options help documents for this command. Defaults to <see cref="Command.Options"/>; commands that
    /// parse some options only on a selected route add them here so they stay documented.
    /// </summary>
    internal virtual IEnumerable<Option> GetHelpOptions() => Options;

    /// <summary>
    /// Returns local options other than <paramref name="excludedOptions"/> and recursive options inherited from parent commands.
    /// </summary>
    protected IReadOnlyList<Option> GetReservedOptions(IReadOnlyCollection<Option> excludedOptions)
    {
        ArgumentNullException.ThrowIfNull(excludedOptions);

        List<Option> options = [.. Options.Where(option => !excludedOptions.Contains(option))];
        for (Command? parent = Parents.OfType<Command>().FirstOrDefault(); parent is not null;
            parent = parent.Parents.OfType<Command>().FirstOrDefault())
        {
            options.AddRange(parent.Options.Where(option => option.Recursive));
        }

        return options;
    }

    internal virtual Task<int> ShowHelpAsync(ParseResult parseResult, HelpCommand help, CancellationToken cancellationToken)
    {
        help.RenderCommandHelp(this);
        return Task.FromResult(0);
    }

    protected static bool UsesJsonFormat<TFormat>(ParseResult parseResult, Option<TFormat> formatOption)
        where TFormat : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(parseResult);
        OptionResult? format = parseResult.GetResult(formatOption);
        // Avoid changing parser errors or preempting help/version actions for malformed options.
        return format is not null && !format.Errors.Any() && format.Tokens.Count == 1
            && string.Equals(format.Tokens[0].Value, "json", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool UsesJsonFormat(ParseResult parseResult, Option<string?> formatOption)
        => parseResult.GetResult(formatOption) is { } format && CanReadValue(format)
            && string.Equals(format.GetValueOrDefault<string?>()?.Trim(), "json", StringComparison.OrdinalIgnoreCase);

    // Version and completion actions can clear parse errors without fixing arity.
    // Reading such a value would add errors and preempt their action.
    protected static bool CanReadValue(OptionResult result)
        => !result.Errors.Any()
            && result.Tokens.Count >= result.Option.Arity.MinimumNumberOfValues
            && result.Tokens.Count <= result.Option.Arity.MaximumNumberOfValues;

    internal StackDescriptor? GetOptionHelpStack(Option option)
    {
        ArgumentNullException.ThrowIfNull(option);
        return _stackOptionHelp.GetValueOrDefault(option);
    }

    /// <summary>
    /// Associates canonical options with a stack heading, leaving options shared by multiple stacks ungrouped.
    /// </summary>
    protected void RegisterStackOptionHelp(StackDescriptor descriptor, IEnumerable<Option> options)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(options);

        foreach (Option option in options)
        {
            if (!_stackOptionHelp.TryGetValue(option, out StackDescriptor? owner))
            {
                _stackOptionHelp.Add(option, descriptor);
            }
            else if (!ReferenceEquals(owner, descriptor))
            {
                _stackOptionHelp[option] = null;
            }
        }
    }

    /// <summary>
    /// Executes the command asynchronously with cancellation support. Parent-only
    /// commands that have subcommands but no execution logic of their own can
    /// inherit the default implementation, which invokes the help action wired
    /// to the root command's <see cref="HelpOption"/> (e.g. Spectre help). The
    /// help action itself decides which command to render help for based on
    /// <see cref="ParseResult.CommandResult"/>, so the user sees help for this
    /// command, not the root.
    /// </summary>
    protected virtual Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        // SCL 2.0.6 adds HelpOption to RootCommand, not to subcommands. Walk
        // from this command up through parents to find the nearest HelpOption.
        Command? current = this;
        while (current is not null)
        {
            HelpOption? helpOption = current.Options.OfType<HelpOption>().FirstOrDefault();
            if (helpOption?.Action is AsynchronousCommandLineAction asyncAction)
            {
                return asyncAction.InvokeAsync(parseResult, cancellationToken);
            }

            if (helpOption?.Action is SynchronousCommandLineAction sync)
            {
                return Task.FromResult(sync.Invoke(parseResult));
            }

            current = current.Parents.OfType<Command>().FirstOrDefault();
        }

        // Fallback: if we still can't find a help action, look at the root
        // result. In practice this is the same lookup, but it's defensive
        // against constructed-but-unparented commands.
        HelpOption? rootHelp = parseResult.RootCommandResult.Command.Options.OfType<HelpOption>().FirstOrDefault();
        if (rootHelp?.Action is AsynchronousCommandLineAction rootAsync)
        {
            return rootAsync.InvokeAsync(parseResult, cancellationToken);
        }

        if (rootHelp?.Action is SynchronousCommandLineAction rootSync)
        {
            return Task.FromResult(rootSync.Invoke(parseResult));
        }

        // Help action not wired (command was constructed outside Parser.CreateCommand,
        // or there is no HelpOption). Nothing meaningful to render — return success.
        return Task.FromResult(0);
    }

    /// <summary>
    /// Adds the optional [path] argument to this command. Call from the constructor
    /// of commands that operate on a project directory.
    /// </summary>
    protected void AddPathArgument()
    {
        PathArgument = new PathArgument();
        Arguments.Add(PathArgument);
    }

    /// <summary>
    /// Returns true when the CLI's global <c>--verbose</c> flag was set for
    /// this invocation. The flag lives on <c>FuncRootCommand</c> as a
    /// recursive option, so this walks from the invoked command up through
    /// its parents to find it. Commands constructed under a bare
    /// <see cref="RootCommand"/> in tests, without the flag wired up, see
    /// the default of <see langword="false"/>.
    /// </summary>
    protected static bool IsVerbose(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);

        Command? current = parseResult.CommandResult.Command;
        while (current is not null)
        {
            Option<bool>? verbose = current.Options
                .OfType<Option<bool>>()
                .FirstOrDefault(o => string.Equals(o.Name, "--verbose", StringComparison.Ordinal));
            if (verbose is not null)
            {
                return parseResult.GetValue(verbose);
            }

            current = current.Parents.OfType<Command>().FirstOrDefault();
        }

        return false;
    }
}
