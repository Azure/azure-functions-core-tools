// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System;
using System.IO;
using AwesomeAssertions;
using Azure.Functions.Cli.Common;
using Xunit;

namespace Azure.Functions.Cli.UnitTests.CommonTests
{
    /// <summary>
    /// Tests for <see cref="GlobalOptions"/> - the helper that detects and strips
    /// <c>--script-root</c> / <c>--prefix</c> (and their <c>--key=value</c> forms)
    /// from the command line before action-level parsing.
    /// </summary>
    public class GlobalOptionsTests
    {
        // ---------- TryGetValue: space form ----------

        [Fact]
        public void TryGetValue_SpaceForm_BeforeCommand_ReturnsTrue()
        {
            var args = new[] { "--script-root", "dist", "start" };

            var found = GlobalOptions.TryGetValue(args, out var index, out var name, out var value);

            found.Should().BeTrue();
            index.Should().Be(0);
            name.Should().Be("--script-root");
            value.Should().Be("dist");
        }

        [Fact]
        public void TryGetValue_SpaceForm_AfterCommand_ReturnsTrue()
        {
            var args = new[] { "start", "--prefix", "dist" };

            var found = GlobalOptions.TryGetValue(args, out var index, out var name, out var value);

            found.Should().BeTrue();
            index.Should().Be(1);
            name.Should().Be("--prefix");
            value.Should().Be("dist");
        }

        // ---------- TryGetValue: equals form ----------

        [Fact]
        public void TryGetValue_EqualsForm_BeforeCommand_ReturnsTrue()
        {
            var args = new[] { "--script-root=dist", "start" };

            var found = GlobalOptions.TryGetValue(args, out var index, out var name, out var value);

            found.Should().BeTrue();
            index.Should().Be(0);
            name.Should().Be("--script-root");
            value.Should().Be("dist");
        }

        [Fact]
        public void TryGetValue_EqualsForm_AfterCommand_ReturnsTrue()
        {
            var args = new[] { "host", "start", "--prefix=dist" };

            var found = GlobalOptions.TryGetValue(args, out var index, out var name, out var value);

            found.Should().BeTrue();
            index.Should().Be(2);
            name.Should().Be("--prefix");
            value.Should().Be("dist");
        }

        [Fact]
        public void TryGetValue_EqualsForm_EmptyValue_ReturnsTrueWithEmptyString()
        {
            var args = new[] { "--script-root=", "start" };

            var found = GlobalOptions.TryGetValue(args, out _, out var name, out var value);

            found.Should().BeTrue();
            name.Should().Be("--script-root");
            value.Should().Be(string.Empty);
        }

        // ---------- TryGetValue: edge cases ----------

        [Fact]
        public void TryGetValue_MissingValueAtEnd_ReturnsTrueWithNullValue()
        {
            // ConsoleApp uses the null value to throw "--script-root requires a <PATH> value."
            var args = new[] { "start", "--script-root" };

            var found = GlobalOptions.TryGetValue(args, out var index, out var name, out var value);

            found.Should().BeTrue();
            index.Should().Be(1);
            name.Should().Be("--script-root");
            value.Should().BeNull();
        }

        [Fact]
        public void TryGetValue_MissingPrefixValueAtEnd_ReturnsTrueWithNullValue()
        {
            var args = new[] { "--prefix" };

            var found = GlobalOptions.TryGetValue(args, out var index, out var name, out var value);

            found.Should().BeTrue();
            index.Should().Be(0);
            name.Should().Be("--prefix");
            value.Should().BeNull();
        }

        [Fact]
        public void TryGetValue_NoGlobalOption_ReturnsFalse()
        {
            var args = new[] { "start", "--port", "8080" };

            var found = GlobalOptions.TryGetValue(args, out var index, out var name, out var value);

            found.Should().BeFalse();
            index.Should().Be(-1);
            name.Should().BeNull();
            value.Should().BeNull();
        }

        [Fact]
        public void TryGetValue_EmptyArgs_ReturnsFalse()
        {
            var found = GlobalOptions.TryGetValue(Array.Empty<string>(), out var index, out var name, out var value);

            found.Should().BeFalse();
            index.Should().Be(-1);
            name.Should().BeNull();
            value.Should().BeNull();
        }

        [Fact]
        public void TryGetValue_IsCaseInsensitive()
        {
            var spaceArgs = new[] { "--Script-Root", "dist", "start" };
            var spaceFound = GlobalOptions.TryGetValue(spaceArgs, out _, out var spaceName, out var spaceValue);
            spaceFound.Should().BeTrue();
            spaceName.Should().Be("--script-root");
            spaceValue.Should().Be("dist");

            var equalsArgs = new[] { "--SCRIPT-ROOT=foo", "start" };
            var equalsFound = GlobalOptions.TryGetValue(equalsArgs, out _, out var equalsName, out var equalsValue);
            equalsFound.Should().BeTrue();
            equalsName.Should().Be("--script-root");
            equalsValue.Should().Be("foo");
        }

        [Fact]
        public void TryGetValue_UnknownEqualsForm_ReturnsFalse()
        {
            // --port=8080 is not a global option - must NOT match.
            var args = new[] { "--port=8080", "start" };

            var found = GlobalOptions.TryGetValue(args, out _, out _, out _);

            found.Should().BeFalse();
        }

        // ---------- FilterOut ----------

        [Fact]
        public void FilterOut_RemovesSpaceForm()
        {
            var args = new[] { "--script-root", "dist", "start" };

            var result = GlobalOptions.FilterOut(args);

            result.Should().Equal("start");
        }

        [Fact]
        public void FilterOut_RemovesEqualsForm()
        {
            var args = new[] { "--prefix=dist", "start" };

            var result = GlobalOptions.FilterOut(args);

            result.Should().Equal("start");
        }

        [Fact]
        public void FilterOut_PreservesUnknownEqualsForm()
        {
            var args = new[] { "--port=8080", "start" };

            var result = GlobalOptions.FilterOut(args);

            result.Should().Equal("--port=8080", "start");
        }

        [Fact]
        public void FilterOut_PreservesValueWhenTokenUnrecognized()
        {
            var args = new[] { "foo", "--bar", "baz" };

            var result = GlobalOptions.FilterOut(args);

            result.Should().Equal("foo", "--bar", "baz");
        }

        [Fact]
        public void FilterOut_RemovesBothFormsInSameCall()
        {
            var args = new[] { "--script-root", "a", "start", "--prefix=b" };

            var result = GlobalOptions.FilterOut(args);

            result.Should().Equal("start");
        }

        [Fact]
        public void FilterOut_IsCaseInsensitive()
        {
            var args = new[] { "--Script-Root", "dist", "start", "--PREFIX=foo" };

            var result = GlobalOptions.FilterOut(args);

            result.Should().Equal("start");
        }

        [Fact]
        public void FilterOut_EmptyArgs_ReturnsEmpty()
        {
            var result = GlobalOptions.FilterOut(Array.Empty<string>());

            result.Should().BeEmpty();
        }

        // ---------- ApplyScriptRoot ----------

        [Fact]
        public void ApplyScriptRoot_ExistingRelativeDirectory_SetsCurrentDirectory()
        {
            var dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            Directory.CreateDirectory(dir);
            var original = Environment.CurrentDirectory;

            try
            {
                GlobalOptions.ApplyScriptRoot(Path.GetFileName(dir));

                Environment.CurrentDirectory.Should().Be(dir);
            }
            finally
            {
                Environment.CurrentDirectory = original;
                Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public void ApplyScriptRoot_NonExistentDirectory_ThrowsCliException()
        {
            var original = Environment.CurrentDirectory;
            var missing = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

            try
            {
                var act = () => GlobalOptions.ApplyScriptRoot(missing);

                act.Should().Throw<CliException>()
                    .WithMessage($"\"{missing}\" doesn't exist.");
                Environment.CurrentDirectory.Should().Be(original);
            }
            finally
            {
                Environment.CurrentDirectory = original;
            }
        }

        [Fact]
        public void ApplyScriptRoot_AbsoluteExistingDirectory_SetsCurrentDirectory()
        {
            var dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            Directory.CreateDirectory(dir);
            var original = Environment.CurrentDirectory;

            try
            {
                GlobalOptions.ApplyScriptRoot(dir);

                Environment.CurrentDirectory.Should().Be(dir);
            }
            finally
            {
                Environment.CurrentDirectory = original;
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
