// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Common;

[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class TelemetryInstrumentationKeyAttribute(string value) : Attribute
{
    public string Value => value;
}
