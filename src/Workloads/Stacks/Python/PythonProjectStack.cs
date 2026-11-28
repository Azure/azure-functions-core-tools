// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.Python;

internal sealed class PythonProjectStack(StackDescriptor descriptor) : IProjectStack, INewProjectDefaults
{
    internal static IReadOnlyDictionary<string, string> V2Attributes { get; } =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string> { ["programmingModel"] = "v2" });

    public StackDescriptor Descriptor { get; } = descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public IReadOnlyList<LanguageDescriptor> SupportedLanguages { get; } = [new("python", "Python", "py")];

    public IReadOnlyDictionary<string, string> Attributes => V2Attributes;
}
