// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.TemplateEngine.Abstractions.Constraints;

namespace Azure.Functions.Cli.Commands.Templating;

internal static class TemplateConstraintDiagnostics
{
    public static string DescribeFailure(string templateIdentity, TemplateConstraintResult failure, bool isNewProject)
    {
        string? guidance = failure.CallToAction;
        if (failure.EvaluationStatus == TemplateConstraintResult.Status.NotEvaluated)
        {
            if (failure.ConstraintType == "func-stack")
            {
                // The native constraint's legacy configuration advice does not apply to transient project facts.
                guidance = isNewProject
                    ? "Check that the workload initializer supplies the attributes required by this project template, " +
                      "or install a compatible workload and template. Report this to the template author."
                    : "Check the project files and the installed workload's stack and attribute detection support. " +
                      "Report this to the template author.";
            }
            else if (string.IsNullOrWhiteSpace(guidance))
            {
                guidance = "Report this to the template author.";
            }
        }

        return $"Template '{templateIdentity}': {failure.ConstraintType} ({failure.EvaluationStatus}): " +
            failure.LocalizedErrorMessage + (string.IsNullOrWhiteSpace(guidance) ? string.Empty : $" {guidance}");
    }
}
