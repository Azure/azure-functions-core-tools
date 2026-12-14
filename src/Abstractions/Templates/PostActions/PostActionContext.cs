// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Microsoft.Extensions.Configuration;

namespace Azure.Functions.Cli.Templates.PostActions;

/// <summary>
/// Provides a workload post action and its evaluated template outputs.
/// </summary>
/// <param name="action">The action to process.</param>
/// <param name="outputs">The evaluated template outputs.</param>
/// <param name="configuration">The template environment configuration.</param>
/// <param name="reporter">The output sink, or null to discard reports.</param>
/// <exception cref="ArgumentNullException">The action, outputs, or configuration is null.</exception>
public class PostActionContext(PostAction action, PostActionOutputs outputs, IConfiguration configuration, IFunctionsReporter? reporter = null)
    : TemplateContext(configuration, reporter)
{
    /// <summary>
    /// Gets the action to process.
    /// </summary>
    public PostAction Action { get; } = action ?? throw new ArgumentNullException(nameof(action));

    /// <summary>
    /// Gets the evaluated template outputs.
    /// </summary>
    public PostActionOutputs Outputs { get; } = outputs ?? throw new ArgumentNullException(nameof(outputs));
}
