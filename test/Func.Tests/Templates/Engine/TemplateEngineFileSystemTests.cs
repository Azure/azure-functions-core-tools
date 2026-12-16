// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Tests.IO;

namespace Azure.Functions.Cli.Tests.Templates.Engine;

public sealed class TemplateEngineFileSystemTests
{
    [Fact]
    public void CreateFile_CreatesReadableAndWritableStream()
    {
        InMemoryFileSystem fileSystem = new();
        fileSystem.AddDirectory("work");
        TemplateEngineFileSystem engineFileSystem = new(fileSystem);

        using Stream stream = engineFileSystem.CreateFile(Path.Combine("work", "template.txt"));
        stream.CanRead.Should().BeTrue();
        stream.CanWrite.Should().BeTrue();

        stream.WriteByte(42);
        stream.Position = 0;
        stream.ReadByte().Should().Be(42);
    }
}
