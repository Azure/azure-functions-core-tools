// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Discovery;

/// <summary>
/// Thrown when a <c>workload.json</c> declares a schema this CLI does not know, typically one written for a newer CLI.
/// Unlike other <see cref="InvalidWorkloadException"/> cases, updating the CLI is the remedy.
/// </summary>
internal sealed class UnsupportedWorkloadSchemaException(string schema, string message) : InvalidWorkloadException(message)
{
    /// <summary>
    /// The <c>$schema</c> value the manifest declared.
    /// </summary>
    public string Schema { get; } = schema;
}
