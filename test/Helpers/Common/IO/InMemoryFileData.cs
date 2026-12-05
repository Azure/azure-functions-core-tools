// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;

namespace Azure.Functions.Cli.TestHelpers.Common.IO;

/// <summary>
/// Contents used to seed a file in an <see cref="InMemoryFileSystem"/>.
/// </summary>
public sealed class InMemoryFileData
{
    public InMemoryFileData(byte[] contents)
    {
        ArgumentNullException.ThrowIfNull(contents);
        Contents = contents;
    }

    public InMemoryFileData(string textContents)
        : this(Encoding.UTF8.GetBytes(textContents ?? throw new ArgumentNullException(nameof(textContents))))
    {
    }

    /// <summary>
    /// Gets the raw file contents.
    /// </summary>
    public byte[] Contents { get; }

    public static implicit operator InMemoryFileData(string textContents) => new(textContents);

    public static implicit operator InMemoryFileData(byte[] contents) => new(contents);
}
