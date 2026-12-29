// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Templates.Packages;
using NuGet.Packaging;

namespace Azure.Functions.Cli.Tests.Templates.Packages;

internal sealed class FixtureTemplatePackageVerifier : TemplatePackageVerifier
{
    protected override Task VerifyPublisherAsync(PackageArchiveReader reader, string packageId, CancellationToken cancellationToken)
        => Task.CompletedTask;
}
