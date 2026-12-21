// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Commands.Start;

/// <summary>
/// Binds one contributor's descriptors to the options of a single run command.
/// </summary>
internal sealed class StartOptionBinding
{
    private readonly IStartHostOptionContributor _contributor;
    private readonly Dictionary<FuncCommandOption, Option> _symbols = [with(ReferenceEqualityComparer.Instance)];

    private StartOptionBinding(IStartHostOptionContributor contributor, IProjectStack stack, StackDescriptor descriptor)
    {
        _contributor = contributor;
        Stack = stack;
        Descriptor = descriptor;
    }

    public IProjectStack Stack { get; }

    public StackDescriptor Descriptor { get; }

    public IEnumerable<Option> Options => _symbols.Values;

    public StartHostConfiguration Configure(ParseResult result) =>
        _contributor.Configure(new CommandOptionAdapter(result, _symbols))
        ?? throw new InvalidOperationException("The option contributor returned a null configuration.");

    public static IReadOnlyList<StartOptionBinding> Bind(Command command, IReadOnlyList<Option> builtInOptions, IEnumerable<IStartHostOptionContributor> contributors)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(builtInOptions);
        ArgumentNullException.ThrowIfNull(contributors);

        List<Candidate> candidates = ReadCandidates(command, contributors);
        if (candidates.Count == 0)
        {
            return [];
        }

        var symbols = builtInOptions.ToDictionary(option => option.Name, StringComparer.Ordinal);
        foreach (Option builtIn in builtInOptions)
        {
            foreach (string alias in builtIn.Aliases)
            {
                symbols.Add(alias, builtIn);
            }
        }

        HashSet<StackDescriptor> rejected = ValidateClaims(command, candidates, symbols);
        List<StartOptionBinding> bindings = [];
        foreach ((StartOptionBinding binding, FuncCommandOption[] options) in candidates)
        {
            if (rejected.Contains(binding.Descriptor))
            {
                continue;
            }

            try
            {
                binding.BindOptions(options, symbols);
            }
            catch (ArgumentException ex)
            {
                ReportError(command, $"Stack '{binding.Descriptor.Identifier}' declared an invalid run option: {ex.Message}");
                continue;
            }

            // Only an accepted contributor may supply a shared option's help text.
            bindings.Add(binding);
            foreach (Option symbol in binding.Options)
            {
                symbols.TryAdd(symbol.Name, symbol);
            }
        }

        return bindings;
    }

    private static List<Candidate> ReadCandidates(Command command, IEnumerable<IStartHostOptionContributor> contributors)
    {
        List<Candidate> candidates = [];
        foreach (IStartHostOptionContributor contributor in contributors)
        {
            IProjectStack stack;
            StackDescriptor? descriptor = null;
            FuncCommandOption[] options;
            try
            {
                stack = contributor.Stack ?? throw new InvalidOperationException("A stack is required.");
                descriptor = stack.Descriptor ?? throw new InvalidOperationException("A stack descriptor is required.");
                IReadOnlyList<FuncCommandOption> declared = contributor.Options ?? throw new InvalidOperationException("An option list is required.");
                options = [.. declared.Distinct<FuncCommandOption>(ReferenceEqualityComparer.Instance)];
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or GracefulException)
            {
                ReportError(command, $"Run option contributor '{descriptor?.Identifier ?? contributor.GetType().Name}' could not declare its options: {ex.Message}");
                continue;
            }

            if (options.Any(option => option is null))
            {
                ReportError(command, $"Stack '{descriptor.Identifier}' declared a null run option.");
                continue;
            }

            if (options.FirstOrDefault(option => option.DeclaresDefault) is { } optionWithDefault)
            {
                ReportError(command, $"Stack '{descriptor.Identifier}' cannot declare a default for run option '{optionWithDefault.Name}'. Apply the default in Configure instead.");
                continue;
            }

            candidates.Add(new Candidate(new StartOptionBinding(contributor, stack, descriptor), options));
        }

        return candidates;
    }

    private static HashSet<StackDescriptor> ValidateClaims(Command command, List<Candidate> candidates, IReadOnlyDictionary<string, Option> builtIns)
    {
        HashSet<StackDescriptor> rejected = [];
        List<Claim> claims = [];
        foreach (IGrouping<StackDescriptor, Candidate> group in candidates.GroupBy(candidate => candidate.Binding.Descriptor))
        {
            if (group.Count() > 1)
            {
                rejected.Add(group.Key);
                ReportError(command, $"Multiple start option contributors are registered for stack '{group.Key.Identifier}'.");
                continue;
            }

            foreach (FuncCommandOption option in group.Single().Options)
            {
                claims.Add(new Claim(option.Name, group.Key, option));
                if (option.ShortName is not null && option.ShortName != option.Name)
                {
                    claims.Add(new Claim(option.ShortName, group.Key, option));
                }
            }
        }

        foreach (IGrouping<string, Claim> group in claims.GroupBy(claim => claim.Token, StringComparer.Ordinal))
        {
            if (builtIns.TryGetValue(group.Key, out Option? builtIn))
            {
                ValidateBuiltIn(command, group, builtIn, rejected);
            }
            else
            {
                ValidateShared(command, group, rejected);
            }
        }

        return rejected;
    }

    private void BindOptions(FuncCommandOption[] options, IReadOnlyDictionary<string, Option> symbols)
    {
        foreach (IGrouping<string, FuncCommandOption> group in options.GroupBy(option => option.Name, StringComparer.Ordinal))
        {
            Option symbol = symbols.GetValueOrDefault(group.Key) ?? CommandOptionAdapter.CreateOption(group.First());
            foreach (FuncCommandOption option in group)
            {
                _symbols.Add(option, symbol);
            }
        }
    }

    private static void ValidateBuiltIn(Command command, IGrouping<string, Claim> claims, Option builtIn, HashSet<StackDescriptor> rejected)
    {
        bool inherited = !command.Options.Contains(builtIn);
        foreach (Claim claim in claims)
        {
            FuncCommandOption option = claim.Option;
            if (inherited)
            {
                rejected.Add(claim.Owner);
                ReportError(command, $"Stack '{claim.Owner.Identifier}' cannot use '{claims.Key}' as a run option name or alias. It is reserved by the CLI.");
            }
            else if (option.Name != builtIn.Name)
            {
                rejected.Add(claim.Owner);
                ReportError(command, $"Stack '{claim.Owner.Identifier}' cannot use '{claims.Key}' for '{option.Name}': it belongs to built-in option '{builtIn.Name}'.");
            }
            else if (claims.Key == option.Name && (builtIn.ValueType != option.ValueType
                || (option.ShortName is not null && !builtIn.Aliases.Contains(option.ShortName))))
            {
                rejected.Add(claim.Owner);
                ReportError(command, $"Stack '{claim.Owner.Identifier}' must reuse built-in option '{builtIn.Name}' with the same value type and no new aliases.");
            }
        }
    }

    private static void ValidateShared(Command command, IGrouping<string, Claim> claims, HashSet<StackDescriptor> rejected)
    {
        Claim first = claims.First();
        foreach (Claim claim in claims.Skip(1))
        {
            if (FindConflict(first, claim) is string difference)
            {
                rejected.UnionWith(claims.Select(item => item.Owner));
                ReportError(command, $"Stacks '{first.Owner.Identifier}' and '{claim.Owner.Identifier}' declare '{claims.Key}' with different {difference}. "
                    + "Use matching declarations or distinct option names.");
                return;
            }
        }
    }

    private static string? FindConflict(Claim first, Claim other)
    {
        if (first.Option.Name != other.Option.Name)
        {
            return "option names";
        }

        // Aliases for the same primary name are checked with that name's declarations.
        if (first.Token != first.Option.Name)
        {
            return null;
        }

        if (first.Option.ValueType != other.Option.ValueType)
        {
            return "value types";
        }

        return first.Option.ShortName != other.Option.ShortName ? "aliases" : null;
    }

    private static void ReportError(Command command, string message) => command.Validators.Add(result => result.AddError(message));

    private readonly record struct Candidate(StartOptionBinding Binding, FuncCommandOption[] Options);

    private readonly record struct Claim(string Token, StackDescriptor Owner, FuncCommandOption Option);
}
