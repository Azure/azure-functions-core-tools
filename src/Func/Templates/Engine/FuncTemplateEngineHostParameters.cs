// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Host-parameter keys under which resolved project context
/// (<see cref="TemplateEngineContext"/>) is exposed to
/// <c>Microsoft.TemplateEngine</c>. The <c>func:</c> prefix keeps them from
/// colliding with the engine's built-in host params (e.g. <c>prefs:language</c>).
/// Func custom constraints and template <c>bind</c> symbols read host parameters through
/// <see cref="Microsoft.TemplateEngine.Abstractions.ITemplateEngineHost.TryGetHostParamDefault(string, out string?)"/>.
/// </summary>
internal static class FuncTemplateEngineHostParameters
{
    public const string StackAttributePrefix = "func:stack:attribute:";

    /// <summary>
    /// Prefix for stack values supplied during project template creation.
    /// </summary>
    public const string StackValuePrefix = "func:stack:value:";

    public static string StackAttribute(string name) => StackAttributePrefix + name;

    public static string StackValue(string name) => StackValuePrefix + name;

    /// <summary>
    /// Resolved project root directory.
    /// </summary>
    public const string ProjectRoot = "func:project-root";

    /// <summary>
    /// Resolved stack (e.g. <c>dotnet</c>, <c>node</c>, <c>python</c>).
    /// </summary>
    public const string Stack = "func:stack";

    /// <summary>
    /// Resolved language (e.g. <c>C#</c>, <c>TypeScript</c>).
    /// </summary>
    public const string Language = "func:language";

    /// <summary>
    /// Resolved extension-bundle version the project targets.
    /// </summary>
    public const string BundleVersion = "func:bundle-version";

    /// <summary>
    /// Resolved extension-bundle ID the project targets.
    /// </summary>
    public const string BundleId = "func:bundle-id";
}
