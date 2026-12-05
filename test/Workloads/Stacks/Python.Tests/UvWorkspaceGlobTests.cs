// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Python.Tests;

public class UvWorkspaceGlobTests
{
    [Theory]
    [InlineData("apps/function-app", "apps/*", false, true)]
    [InlineData("apps/serverless/function-app", "apps/*", false, false)]
    [InlineData("apps/serverless/function-app", "apps/**", false, true)]
    [InlineData("apps/serverless/function-app", "apps/*", true, true)]
    public void Matches_UsesUvMemberAndExclusionSeparatorRules(string path, string pattern, bool isExclusion, bool expected)
    {
        string workspace = Path.GetFullPath("workspace");
        string project = Path.GetFullPath(path, workspace);

        bool matches = UvWorkspaceGlob.Matches(workspace, project, pattern, isExclusion);

        matches.Should().Be(expected);
    }
}
