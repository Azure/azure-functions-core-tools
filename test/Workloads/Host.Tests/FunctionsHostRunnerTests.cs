// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Azure.WebJobs.Script;

namespace Azure.Functions.Cli.Workloads.Host.Tests;

public sealed class FunctionsHostRunnerTests
{
    [Fact]
    public void CreateHostOptions_SecretsPathProvided_UsesIt()
    {
        string secretsPath = Path.Combine(Path.GetTempPath(), "func-home", "host", "secrets", "abc");

        ScriptApplicationHostOptions options = FunctionsHostRunner.CreateHostOptions("/app", secretsPath);

        options.SecretsPath.Should().Be(Path.GetFullPath(secretsPath));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("relative/secrets")]
    public void CreateHostOptions_SecretsPathMissingOrRelative_Throws(string? secretsPath)
    {
        Action act = () => FunctionsHostRunner.CreateHostOptions("/app", secretsPath);

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{FunctionsHostRunner.SecretsPathEnvironmentVariable}*");
    }
}
