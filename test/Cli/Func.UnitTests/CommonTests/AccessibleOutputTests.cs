// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using AwesomeAssertions;
using Azure.Functions.Cli.Common;
using Xunit;

namespace Azure.Functions.Cli.UnitTests.CommonTests
{
    public class AccessibleOutputTests
    {
        [Fact]
        public void Row_LabelsEveryValueInOrder()
        {
            var result = AccessibleOutput.Row(("Name", "MyFunc"), ("Trigger", "httpTrigger"), ("URL", "http://localhost/api/MyFunc"));

            result.Should().Be("Name: MyFunc, Trigger: httpTrigger, URL: http://localhost/api/MyFunc");
        }

        [Fact]
        public void Row_PreservesEmptyAndLongValues()
        {
            var value = new string('x', 500);

            AccessibleOutput.Row(("Empty", string.Empty), ("Description", value))
                .Should().Be($"Empty: , Description: {value}");
            AccessibleOutput.Row().Should().BeEmpty();
        }
    }
}
