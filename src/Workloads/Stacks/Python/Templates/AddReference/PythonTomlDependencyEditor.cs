// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace Azure.Functions.Cli.Workloads.Python.Templates.AddReference;

internal static class PythonTomlDependencyEditor
{
    /// <summary>
    /// Adds a dependency to a conventional project table without rewriting the existing TOML.
    /// </summary>
    /// <exception cref="PythonDependencyManifestException">The TOML is malformed, unsupported, or conflicts with the reference.</exception>
    internal static string AddReference(string content, PythonPackageReference reference)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(reference);

        DocumentSyntax document = SyntaxParser.Parse(content, validate: true);
        if (document.HasErrors)
        {
            // Parser diagnostics may include the full definition of a duplicate key.
            throw new PythonDependencyManifestException("The document is not valid TOML. Fix its syntax or duplicate keys before editing dependencies.");
        }

        TableSyntax project = GetProjectTable(document);
        ArraySyntax? dependencies = GetDependencies(project);
        if (HasSourceOverride(document, reference.NormalizedName))
        {
            throw new PythonDependencyManifestException($"'{reference.Name}' has a tool.uv.sources override. Reconcile this dependency manually.");
        }

        if (dependencies is not null && reference.IsAlreadyDeclared(ReadStringArray(dependencies, "dependencies")))
        {
            return content;
        }

        // The validated package name and specifier contain no TOML string delimiters or escapes.
        string declaration = $"\"{reference.Declaration}\"";
        return dependencies is null
            ? InsertDependencies(content, project, declaration)
            : AppendDependency(content, dependencies, declaration);
    }

    private static TableSyntax GetProjectTable(DocumentSyntax document)
    {
        TableSyntax? project = null;
        foreach (TableSyntaxBase table in document.Tables)
        {
            KeySyntax name = table.Name!;
            if (GetKeyName(name.Key!) != "project")
            {
                continue;
            }

            if (name.DotKeys.ChildrenCount == 0)
            {
                project = table as TableSyntax;
            }
            else if (GetKeyName(name.DotKeys.GetChild(0)!.Key!) is "dependencies" or "dynamic")
            {
                throw new PythonDependencyManifestException("project.dependencies and project.dynamic must be arrays, not tables. Edit them manually.");
            }
        }

        return project ?? throw new PythonDependencyManifestException("A conventional [project] table is required. Declare this dependency manually.");
    }

    private static ArraySyntax? GetDependencies(TableSyntax project)
    {
        ArraySyntax? dependencies = null;
        foreach (KeyValueSyntax item in project.Items)
        {
            KeySyntax key = item.Key!;
            string name = GetKeyName(key.Key!);
            if (name is not ("dependencies" or "dynamic"))
            {
                continue;
            }

            if (key.DotKeys.ChildrenCount != 0 || item.Value is not ArraySyntax array)
            {
                throw new PythonDependencyManifestException($"project.{name} must be an array of strings. Edit it manually.");
            }

            if (name == "dependencies")
            {
                dependencies = array;
            }
            else if (ReadStringArray(array, name).Contains("dependencies", StringComparer.Ordinal))
            {
                throw new PythonDependencyManifestException("project.dependencies is listed in project.dynamic. Declare this dependency manually.");
            }
        }

        return dependencies;
    }

    private static List<string> ReadStringArray(ArraySyntax array, string name)
    {
        List<string> values = [];
        foreach (ArrayItemSyntax item in array.Items)
        {
            if (item.Value is not StringValueSyntax { Value: string value })
            {
                throw new PythonDependencyManifestException($"project.{name} must be an array of strings. Edit it manually.");
            }

            values.Add(value);
        }

        return values;
    }

    private static bool HasSourceOverride(DocumentSyntax document, string normalizedName)
    {
        if (HasSourceOverride(document.KeyValues, [], normalizedName))
        {
            return true;
        }

        foreach (TableSyntaxBase table in document.Tables)
        {
            string[] path = GetKeyPath(table.Name!);
            if (IsMatchingSource(path, normalizedName)
                || (IsSourceScope(path) && HasSourceOverride(table.Items, path, normalizedName)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasSourceOverride(IEnumerable<KeyValueSyntax> entries, string[] parent, string normalizedName)
    {
        foreach (KeyValueSyntax entry in entries)
        {
            // Resolve dotted and inline keys by segment; a quoted package key may contain a literal dot.
            string[] path = [.. parent, .. GetKeyPath(entry.Key!)];
            if (IsMatchingSource(path, normalizedName)
                || (IsSourceScope(path) && entry.Value is InlineTableSyntax inline
                    && HasSourceOverride(inline.Items.Select(item => item.KeyValue!), path, normalizedName)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSourceScope(ReadOnlySpan<string> path)
        => path is [] or ["tool"] or ["tool", "uv"] or ["tool", "uv", "sources"];

    private static bool IsMatchingSource(ReadOnlySpan<string> path, string normalizedName)
        => path is ["tool", "uv", "sources", string packageName, ..]
        && PythonPackageReference.NormalizeName(packageName) == normalizedName;

    private static string[] GetKeyPath(KeySyntax key)
        => [GetKeyName(key.Key!), .. key.DotKeys.Select(part => GetKeyName(part.Key!))];

    private static string GetKeyName(BareKeyOrStringValueSyntax key) => key switch
    {
        BareKeySyntax { Key.Text: string text } => text,
        StringValueSyntax { Value: string value } => value,
        _ => throw new InvalidOperationException("The validated TOML document contains an unrecognized key node."),
    };

    private static string InsertDependencies(string content, TableSyntax project, string declaration)
    {
        string entry = $"dependencies = [{declaration}]";
        int count = project.Items.ChildrenCount;
        SyntaxToken? endOfLine = count == 0 ? project.EndOfLineToken : project.Items.GetChild(count - 1)!.EndOfLineToken;
        return endOfLine is not null
            ? content.Insert(EndOffset(endOfLine), entry + endOfLine.Text)
            : content + NewLineBefore(content, LineStart(content, content.Length)) + entry;
    }

    private static string AppendDependency(string content, ArraySyntax array, string declaration)
    {
        int count = array.Items.ChildrenCount;
        ArrayItemSyntax? last = count > 0 ? array.Items.GetChild(count - 1) : null;
        int close = array.CloseBracket!.Span.Offset;
        int closeLineStart = LineStart(content, close);
        ReadOnlySpan<char> closeIndent = content.AsSpan(closeLineStart, close - closeLineStart);

        // A closing bracket on its own line leaves room to add an item without moving existing comments.
        if (IsIndent(closeIndent))
        {
            string indent = GetItemIndent(content, array, closeIndent);
            bool needsSeparator = last is not null && last.Comma is null;
            string entry = indent + declaration + (needsSeparator ? string.Empty : ",") + NewLineBefore(content, closeLineStart);
            string updated = content.Insert(closeLineStart, entry);
            return needsSeparator ? updated.Insert(EndOffset(last!.Value!), ",") : updated;
        }

        if (last is null)
        {
            return content.Insert(EndOffset(array.OpenBracket!), declaration);
        }

        return last.Comma is { } comma
            ? content.Insert(EndOffset(comma), $" {declaration},")
            : content.Insert(EndOffset(last.Value!), $", {declaration}");
    }

    private static string GetItemIndent(string content, ArraySyntax array, ReadOnlySpan<char> closeIndent)
    {
        int lineStart = content.Length;
        int firstNonIndent = -1;
        foreach (ArrayItemSyntax item in array.Items.Reverse())
        {
            int start = item.Value!.Span.Offset;
            if (start < lineStart)
            {
                lineStart = LineStart(content, start);
                int textOffset = content.AsSpan(lineStart, start - lineStart).IndexOfAnyExcept(' ', '\t');
                firstNonIndent = textOffset < 0 ? start : lineStart + textOffset;
            }

            if (start == firstNonIndent)
            {
                return content[lineStart..start];
            }
        }

        return string.Concat(closeIndent, "    ");
    }

    private static int EndOffset(SyntaxNodeBase node) => node.Span.Offset + node.Span.Length;

    private static int LineStart(string content, int offset) => content.AsSpan(0, offset).LastIndexOf('\n') + 1;

    private static bool IsIndent(ReadOnlySpan<char> text) => text.Trim(" \t").IsEmpty;

    private static string NewLineBefore(string content, int lineStart)
        => lineStart >= 2 && content[lineStart - 2] == '\r' ? "\r\n" : "\n";
}
