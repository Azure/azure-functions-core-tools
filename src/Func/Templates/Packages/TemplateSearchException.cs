// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Reports that the template search index is unconfigured, unreachable, or invalid.
/// </summary>
internal sealed class TemplateSearchException(string message, Exception? innerException = null) : Exception(message, innerException);
