// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.Packages;

internal sealed class PreparedTemplatePackage(TemplateNuGetInstallerFactory factory, Guid token) : IDisposable
{
    internal const string InstallTokenKey = "FuncCliPreparedTemplatePackage";

    private TemplateNuGetInstallerFactory? _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    internal Guid Token { get; } = token;

    public void Dispose() => Interlocked.Exchange(ref _factory, null)?.ReleasePreparedPackage(Token);
}
