// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Projects;
using TestFileSystem = Azure.Functions.Cli.TestHelpers.Common.IO.InMemoryFileSystem;

namespace Azure.Functions.Cli.Workloads.Python.Tests;

public class PythonProjectStackTests
{
    [Fact]
    public async Task ReadProjectAttributesAsync_DefaultReturnsNoFactsAndValidatesInputs()
    {
        IProjectStack stack = PythonWorkloadTests.Stack;
        Azure.Functions.Cli.IO.IDirectory directory =
            new TestFileSystem().GetDirectory(Path.Combine(Path.GetTempPath(), "unused-project"));

        IEnumerable<KeyValuePair<string, string>> attributes = await stack.ReadProjectAttributesAsync(
            directory, TestContext.Current.CancellationToken);

        attributes.Should().BeEmpty();
        await Assert.ThrowsAsync<ArgumentNullException>(() => stack.ReadProjectAttributesAsync(
            null!, TestContext.Current.CancellationToken).AsTask());
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => stack.ReadProjectAttributesAsync(directory, cancellation.Token).AsTask());
    }

    [Fact]
    public async Task GetInitTemplateAsync_SelectsIdentityAndSkipsAdoption()
    {
        PythonProjectStack stack = PythonWorkloadTests.Stack;
        ProjectInitContext context = new(ProjectInitOperation.Create, stack.SupportedLanguages[0],
            new TestFileSystem().GetDirectory(Path.Combine(Path.GetTempPath(), "unused-project")), "App");

        (await stack.GetInitTemplateAsync(context, TestContext.Current.CancellationToken)).Should().Be("Azure.Functions.Cli.Python.Project.Python");
        (await stack.GetInitTemplateAsync(context with { Operation = ProjectInitOperation.Adopt },
            TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Fact]
    public async Task GetInitTemplateAsync_RejectsInvalidInputsAndCancellation()
    {
        PythonProjectStack stack = PythonWorkloadTests.Stack;
        ProjectInitContext context = new(ProjectInitOperation.Create, stack.SupportedLanguages[0],
            new TestFileSystem().GetDirectory(Path.Combine(Path.GetTempPath(), "unused-project")), null);
        await Assert.ThrowsAsync<ArgumentNullException>(() => stack.GetInitTemplateAsync(null!, TestContext.Current.CancellationToken).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => stack.GetInitTemplateAsync(
            context with { Language = new("unknown", "Unknown") }, TestContext.Current.CancellationToken).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => stack.GetInitTemplateAsync(
            context with { Operation = (ProjectInitOperation)99 }, TestContext.Current.CancellationToken).AsTask());
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => stack.GetInitTemplateAsync(context, cancellation.Token).AsTask());
        FluentActions.Invoking(() => new PythonProjectStack(null!)).Should().Throw<ArgumentNullException>();
    }
}
