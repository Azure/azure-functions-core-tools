// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Projects;
using TestFileSystem = Azure.Functions.Cli.TestHelpers.Common.IO.InMemoryFileSystem;

namespace Azure.Functions.Cli.Workloads.DotNet.Tests;

public class DotNetProjectStackTests
{
    [Theory]
    [InlineData("csharp", "Azure.Functions.Cli.DotNet.Project.CSharp")]
    [InlineData("fsharp", "Azure.Functions.Cli.DotNet.Project.FSharp")]
    public async Task GetInitTemplateAsync_SelectsIdentityAndSkipsAdoption(string language, string identity)
    {
        DotNetProjectStack stack = DotNetWorkloadTests.Stack;
        ProjectInitContext context = new(ProjectInitOperation.Create,
            stack.SupportedLanguages.Single(l => l.LanguageIdentifier == language),
            new TestFileSystem().GetDirectory(Path.Combine(Path.GetTempPath(), "unused-project")), "App");

        (await stack.GetInitTemplateAsync(context, TestContext.Current.CancellationToken)).Should().Be(identity);
        (await stack.GetInitTemplateAsync(context with { Operation = ProjectInitOperation.Adopt },
            TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Fact]
    public async Task GetInitTemplateAsync_RejectsInvalidInputsAndCancellation()
    {
        DotNetProjectStack stack = DotNetWorkloadTests.Stack;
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
        FluentActions.Invoking(() => new DotNetProjectStack(null!)).Should().Throw<ArgumentNullException>();
    }
}
