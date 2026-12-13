// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Discovery;

/// <summary>
/// Thrown when a <c>workload.json</c> declares <c>minCliVersion</c> or <c>requiredCapabilities</c> incorrectly, or a v2
/// <c>kind: workload</c> manifest omits <c>minCliVersion</c>. Reinstalling the same version can't fix it.
/// </summary>
internal sealed class InvalidWorkloadRequirementException(string message) : InvalidWorkloadException(message);
