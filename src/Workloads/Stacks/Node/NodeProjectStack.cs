// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.Node;

internal sealed class NodeProjectStack(StackDescriptor descriptor) : IProjectStack
{
    internal static LanguageDescriptor JavaScript { get; } = new("javascript", "JavaScript", "js");
    internal static LanguageDescriptor TypeScript { get; } = new("typescript", "TypeScript", "ts");

    internal static IReadOnlyDictionary<string, string> V3Attributes { get; } =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string> { ["programmingModel"] = "v3" });

    internal static IReadOnlyDictionary<string, string> V4Attributes { get; } =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string> { ["programmingModel"] = "v4" });

    public StackDescriptor Descriptor { get; } = descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public IReadOnlyList<LanguageDescriptor> SupportedLanguages { get; } = [JavaScript, TypeScript];
}
