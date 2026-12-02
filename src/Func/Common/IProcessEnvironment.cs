// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Common;

/// <summary>
/// Reads and writes environment variables in the current CLI process.
/// </summary>
internal interface IProcessEnvironment
{
    /// <summary>Returns the value of <paramref name="name"/>, or <c>null</c> when unset.</summary>
    public string? Get(string name);

    /// <summary>Sets <paramref name="name"/> to <paramref name="value"/> in the current process.</summary>
    public void Set(string name, string? value);
}
