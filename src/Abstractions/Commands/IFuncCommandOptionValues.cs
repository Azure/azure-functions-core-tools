// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Commands;

/// <summary>
/// Reads the options declared by one command or contributor for the current invocation.
/// </summary>
public interface IFuncCommandOptionValues
{
    /// <summary>
    /// Reads the parsed value using the same descriptor instance that declared the option.
    /// </summary>
    /// <returns>The supplied value, the option's declared default, or <c>default(T)</c> when neither is present.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="option"/> is null.</exception>
    /// <exception cref="ArgumentException">The caller did not declare this descriptor instance.</exception>
    public T? GetValue<T>(FuncCommandOption<T> option);
}
