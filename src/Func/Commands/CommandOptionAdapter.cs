// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.Reflection;

namespace Azure.Functions.Cli.Commands;

/// <summary>
/// Translates workload descriptors to parser options and reads them through the calling workload's bindings.
/// </summary>
internal sealed class CommandOptionAdapter(ParseResult parseResult, IReadOnlyDictionary<FuncCommandOption, Option> bindings) : IFuncCommandOptionValues
{
    private static readonly MethodInfo _createOptionMethod =
        typeof(CommandOptionAdapter).GetMethod(nameof(CreateTypedOption), BindingFlags.NonPublic | BindingFlags.Static)!;

    private readonly ParseResult _parseResult = parseResult ?? throw new ArgumentNullException(nameof(parseResult));
    private readonly IReadOnlyDictionary<FuncCommandOption, Option> _bindings = bindings ?? throw new ArgumentNullException(nameof(bindings));

    public static Option CreateOption(FuncCommandOption descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return (Option)_createOptionMethod.MakeGenericMethod(descriptor.ValueType)
            .Invoke(null, BindingFlags.DoNotWrapExceptions, null, [descriptor], null)!;
    }

    public T? GetValue<T>(FuncCommandOption<T> option)
    {
        ArgumentNullException.ThrowIfNull(option);
        if (!_bindings.TryGetValue(option, out Option? symbol))
        {
            throw new ArgumentException($"Option '{option.Name}' was not declared. Pass the same FuncCommandOption instance exposed through Options.", nameof(option));
        }

        // ParseResult.GetValue replaces missing collections and null collection defaults with empty collections.
        return _parseResult.GetResult(symbol) is { } result ? result.GetValueOrDefault<T>() : default;
    }

    private static Option<T> CreateTypedOption<T>(FuncCommandOption<T> descriptor)
    {
        string[] aliases = descriptor.ShortName is null ? [] : [descriptor.ShortName];
        var option = new Option<T>(descriptor.Name, aliases) { Description = descriptor.Description };
        if (descriptor.HasDefaultValue)
        {
            option.DefaultValueFactory = _ => descriptor.DefaultValue;
        }

        return option;
    }
}
