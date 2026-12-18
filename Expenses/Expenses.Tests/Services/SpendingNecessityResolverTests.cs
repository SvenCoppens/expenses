using Expenses.Models.Entities;
using Expenses.Models.Enums;
using Expenses.Services.Categories;
using FluentAssertions;
using Xunit;

namespace Expenses.Tests.Services;

public sealed class SpendingNecessityResolverTests
{
    [Theory]
    [InlineData(SpendingNecessity.Essential)]
    [InlineData(SpendingNecessity.Discretionary)]
    public void Resolve_MainCategoryOnly_ReturnsMainValue(SpendingNecessity main)
    {
        // Act
        var result = SpendingNecessityResolver.Resolve(main, null);

        // Assert
        result.Should().Be(main);
    }

    [Theory]
    [InlineData(SpendingNecessity.Essential, SpendingNecessity.Discretionary)]
    [InlineData(SpendingNecessity.Discretionary, SpendingNecessity.Essential)]
    public void Resolve_SubcategoryOverride_WinsBothWays(SpendingNecessity main, SpendingNecessity sub)
    {
        // Act
        var result = SpendingNecessityResolver.Resolve(main, sub);

        // Assert
        result.Should().Be(sub);
    }

    [Fact]
    public void Resolve_InheritingSubcategory_ReturnsMainValue()
    {
        // Arrange
        var main = new Category { Name = "Housing", Necessity = SpendingNecessity.Essential };
        var sub = new Category { Name = "Rent", ParentCategoryId = main.Id, Necessity = null };

        // Act
        var result = SpendingNecessityResolver.Resolve(main, sub);

        // Assert
        result.Should().Be(SpendingNecessity.Essential);
    }

    [Fact]
    public void Resolve_Uncategorized_IsDiscretionary()
    {
        // Act
        var result = SpendingNecessityResolver.Resolve((Category?)null, null);

        // Assert
        result.Should().Be(SpendingNecessity.Discretionary);
    }

    [Theory]
    [InlineData(SpendingNecessity.Essential, SpendingNecessity.Essential, null)]
    [InlineData(SpendingNecessity.Essential, SpendingNecessity.Discretionary, SpendingNecessity.Essential)]
    [InlineData(SpendingNecessity.Discretionary, null, null)]
    [InlineData(SpendingNecessity.Essential, null, SpendingNecessity.Essential)]
    public void AsSubcategoryValue_InheritsOnlyWhenEqualToNewParent(
        SpendingNecessity effective, SpendingNecessity? newParent, SpendingNecessity? expected)
    {
        // Act
        var result = SpendingNecessityResolver.AsSubcategoryValue(effective, newParent);

        // Assert
        result.Should().Be(expected);
    }
}
