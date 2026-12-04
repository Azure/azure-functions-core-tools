// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Describes whether installation changed the managed package inventory.
/// </summary>
internal enum TemplatePackageInstallResult
{
    Installed,
    AlreadyInstalled,
}
