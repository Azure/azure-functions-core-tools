// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Tests.Projects;

public class FunctionsProjectItemsTests
{
    [Fact]
    public void AddAndGet_DeclaredTypeAndItsStringNameAreDistinctKeys()
    {
        var items = new FunctionsProjectItems();
        ITestItem expected = new TestItem();

        items.Add<ITestItem>(expected);
        items.Add(typeof(ITestItem).ToString(), "named item");

        items.Get<ITestItem>().Should().BeSameAs(expected);
        items.Get(typeof(ITestItem).ToString()).Should().Be("named item");
        items.ContainsKey(typeof(ITestItem)).Should().BeTrue();
    }

    [Fact]
    public void AddAndGet_StringKey_RoundTripsValue()
    {
        var items = new FunctionsProjectItems();

        items.Add("shared-key", "value");

        items.Get<string>("shared-key").Should().Be("value");
        items.Get("shared-key").Should().Be("value");
    }

    [Fact]
    public void TryGet_WhenItemIsMissing_ReturnsFalse()
    {
        var items = new FunctionsProjectItems();

        items.TryGet<ITestItem>(out ITestItem? value).Should().BeFalse();
        value.Should().BeNull();
    }

    [Fact]
    public void Get_WhenItemIsMissing_ThrowsKeyNotFoundException()
    {
        var items = new FunctionsProjectItems();

        Action act = () => items.Get<ITestItem>();

        act.Should().Throw<KeyNotFoundException>();
    }

    [Fact]
    public void Get_WhenItemHasWrongType_ThrowsInvalidOperationException()
    {
        var items = new FunctionsProjectItems();
        items.Add("shared-key", "value");

        Action act = () => items.Get<int>("shared-key");

        act.Should().Throw<InvalidOperationException>();
        items.TryGet<int>("shared-key", out _).Should().BeFalse();
    }

    [Fact]
    public void Add_WhenTypeKeyAlreadyExists_ThrowsArgumentException()
    {
        var items = new FunctionsProjectItems();
        items.Add<ITestItem>(new TestItem());

        Action act = () => items.Add<ITestItem>(new TestItem());

        act.Should().Throw<ArgumentException>();
    }

    private interface ITestItem
    {
    }

    private sealed class TestItem : ITestItem
    {
    }
}
