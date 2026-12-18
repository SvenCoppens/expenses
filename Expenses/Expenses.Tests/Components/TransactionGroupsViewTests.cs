using Bunit;
using Expenses.Common;
using Expenses.Components.Pages;
using Expenses.Models.DTOs;
using Expenses.Models.Enums;
using Expenses.Tests.Fixtures;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace Expenses.Tests.Components;

public sealed class TransactionGroupsViewTests : BunitTestContext
{
    private static readonly Guid GroupId = Guid.NewGuid();

    private static readonly TransactionDto Hotel = Member("Hotel", new DateOnly(2026, 5, 2), 400m, TransactionType.Expense);
    private static readonly TransactionDto Tapas = Member("Tapas", new DateOnly(2026, 5, 1), 120m, TransactionType.Expense);
    private static readonly TransactionDto Payback = Member("Payback", new DateOnly(2026, 5, 3), 60m, TransactionType.Refund);
    private static readonly TransactionDto Lunch = new(
        Guid.NewGuid(), new DateOnly(2026, 5, 4), 9m, "Lunch", TransactionType.Expense,
        null, null, null, null, null, DateTime.UtcNow);

    private static readonly TransactionGroupDto Barcelona = new(
        Id: GroupId,
        Name: "Barcelona",
        Notes: null,
        GroupDate: new DateOnly(2026, 5, 1),
        FirstDate: new DateOnly(2026, 5, 1),
        LastDate: new DateOnly(2026, 5, 3),
        ItemCount: 3,
        NetAmount: 460m,
        EffectiveCategoryId: null,
        EffectiveCategoryName: null,
        EffectiveSubcategoryId: null,
        EffectiveSubcategoryName: null,
        CategoryOverrideId: null,
        SubcategoryOverrideId: null,
        Members: [Hotel, Tapas, Payback]);

    private static TransactionDto Member(string description, DateOnly date, decimal amount, TransactionType type) =>
        new(Guid.NewGuid(), date, amount, description, type, null, null, null, null, null, DateTime.UtcNow,
            TransactionGroupId: GroupId, TransactionGroupName: "Barcelona");

    public TransactionGroupsViewTests()
    {
        MockCategoryService.GetCategoriesAsync(DefaultUserId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<CategoryDto>>.Success([]));
        MockTransactionGroupService.GetTransactionGroupsAsync(DefaultUserId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<TransactionGroupDto>>.Success([Barcelona]));
        MockTransactionGroupService.GetTransactionGroupsByIdsAsync(DefaultUserId, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<TransactionGroupDto>>.Success([Barcelona]));
    }

    private void ReturnTransactions(params TransactionDto[] transactions) =>
        MockTransactionService.GetTransactionsAsync(DefaultUserId, Arg.Any<TransactionFilter>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<TransactionDto>>.Success(transactions));

    [Fact]
    public void Transactions_DefaultView_ShowsOneCollapsedRowPerTransactionGroupWithNet()
    {
        ReturnTransactions(Hotel, Tapas, Payback, Lunch);

        var cut = RenderComponent<Transactions>();

        cut.Find("[data-testid='view-mode-transaction-groups']").GetAttribute("aria-pressed").Should().Be("true");
        var groupRow = cut.Find("[data-testid='transaction-group-row-Barcelona']");
        groupRow.QuerySelector("[data-testid='transaction-group-item-count']")!.TextContent.Should().Contain("3 items");
        groupRow.QuerySelector("[data-testid='transaction-group-net']")!.TextContent.Trim().Should().Be("-€460.00");
        cut.Markup.Should().NotContain("Hotel", "a fully matching group starts collapsed");
        cut.Markup.Should().Contain("Lunch");
        cut.Markup.Should().Contain("469.00", "the expenses total counts the group's net plus the lunch");
    }

    [Fact]
    public void Transactions_GroupPartlyMatchingFilter_ListsMatchingMembersWithOwnAmounts()
    {
        ReturnTransactions(Tapas);

        var cut = RenderComponent<Transactions>();

        cut.Find("[data-testid='transaction-group-row-Barcelona']");
        var memberRows = cut.FindAll("tr.transaction-group-member");
        memberRows.Should().Contain(r => r.TextContent.Contains("Tapas") && r.TextContent.Contains("120.00"));
        cut.Markup.Should().NotContain("Hotel");
        cut.Find("[data-testid='transaction-group-show-all-Barcelona']").TextContent.Should().Contain("Show all 3 items");
    }

    [Fact]
    public void Transactions_PaidWithMatchesOneMember_ShowsGroupWithFullNetAndOnlyThatMember()
    {
        // The service returns only the members paid with the selected method; the group still counts in full.
        var tapasWithVouchers = Tapas with { PaymentMethod = PaymentMethod.MealVouchers };
        ReturnTransactions(tapasWithVouchers);

        var cut = RenderComponent<Transactions>();

        var groupRow = cut.Find("[data-testid='transaction-group-row-Barcelona']");
        groupRow.QuerySelector("[data-testid='transaction-group-net']")!.TextContent.Trim().Should().Be("-€460.00");
        cut.FindAll("tr.transaction-group-member").Should().Contain(r => r.TextContent.Contains("Tapas") && r.TextContent.Contains("120.00"));
        cut.Markup.Should().NotContain("Hotel");
        cut.Find("[data-testid='summary-total-expenses']").TextContent.Should().Contain("460.00", "a shown group counts with its full net");
    }

    [Fact]
    public void Transactions_ShowAll_ExpandsGroupAndDimsNonMatchingMembers()
    {
        ReturnTransactions(Tapas);
        var cut = RenderComponent<Transactions>();

        cut.Find("[data-testid='transaction-group-show-all-Barcelona']").Click();

        cut.Markup.Should().Contain("Hotel");
        cut.FindAll("tr.transaction-group-member-dimmed").Should().HaveCount(2);
    }

    [Fact]
    public void Transactions_ItemsView_ShowsEveryTransactionWithGroupBadge()
    {
        ReturnTransactions(Hotel, Tapas, Payback, Lunch);
        var cut = RenderComponent<Transactions>();

        cut.Find("[data-testid='view-mode-items']").Click();

        cut.FindAll("[data-testid='transaction-group-row-Barcelona']").Should().BeEmpty();
        cut.FindAll("[data-testid='transaction-group-badge']").Should().HaveCount(3);
        cut.Markup.Should().Contain("Hotel").And.Contain("Lunch");
    }

    [Fact]
    public void Transactions_WithTransactionGroupIdQuery_FiltersToThatGroupOverAllTime()
    {
        Services.GetRequiredService<NavigationManager>()
            .NavigateTo($"transactions?transactionGroupId={GroupId:D}");
        ReturnTransactions(Hotel, Tapas, Payback);

        var cut = RenderComponent<Transactions>();

        MockTransactionService.Received().GetTransactionsAsync(
            DefaultUserId,
            Arg.Is<TransactionFilter>(f => f.TransactionGroupId == GroupId && f.StartDate == null && f.EndDate == null),
            Arg.Any<CancellationToken>());
        cut.Find("[data-testid='transaction-group-filter-chip']").TextContent.Should().Contain("Barcelona");
    }

    [Fact]
    public void Transactions_AddSelectedIncomeToTransactionGroup_AsksToConvertBeforeAdding()
    {
        var income = new TransactionDto(
            Guid.NewGuid(), new DateOnly(2026, 5, 5), 30m, "Tikkie", TransactionType.Income,
            null, null, null, null, null, DateTime.UtcNow);
        ReturnTransactions(income);
        MockTransactionGroupService
            .AddTransactionsAsync(DefaultUserId, GroupId, Arg.Any<IReadOnlyList<Guid>>(), true, Arg.Any<CancellationToken>())
            .Returns(Result<TransactionGroupMembershipResult>.Success(new TransactionGroupMembershipResult(GroupId, 1, 0, 1, 0)));
        var cut = RenderComponent<Transactions>();

        cut.Find("tbody input[type='checkbox']").Change(true);
        cut.Find("[data-testid='add-to-transaction-group']").Click();
        cut.Find("#transaction-group-target").Change(GroupId.ToString());
        cut.Find("[data-testid='transaction-group-panel-submit']").Click();

        // First click: confirmation only.
        cut.Find("[data-testid='transaction-group-panel-confirmation']").TextContent.Should().Contain("will become Refund");
        MockTransactionGroupService.DidNotReceiveWithAnyArgs()
            .AddTransactionsAsync(default!, default, default!, default, default);

        cut.Find("[data-testid='transaction-group-panel-submit']").Click();

        MockTransactionGroupService.Received(1).AddTransactionsAsync(
            DefaultUserId, GroupId, Arg.Is<IReadOnlyList<Guid>>(ids => ids.Single() == income.Id), true, Arg.Any<CancellationToken>());
    }
}
