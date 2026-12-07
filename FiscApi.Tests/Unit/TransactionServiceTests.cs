using FiscApi.DTOs;
using FiscApi.Models;
using FiscApi.Repositories;
using FiscApi.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FiscApi.Tests.Unit;

/// <summary>TransactionService's business rules with a mocked repository.</summary>
public class TransactionServiceTests
{
    private readonly Mock<ITransactionRepository> _repository = new Mock<ITransactionRepository>();
    private readonly Mock<IReceiptStorage> _receipts = new Mock<IReceiptStorage>();
    private readonly TransactionService _service;

    public TransactionServiceTests()
    {
        _service = new TransactionService(_repository.Object, _receipts.Object, NullLogger<TransactionService>.Instance);
        _repository.Setup(r =>
                r.AddAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Transaction t, CancellationToken _) =>
            {
                t.Id = 42;

                return t;
            });
    }

    private void GivenStored(params Transaction[] transactions)
    {
        _repository.Setup(r =>
                r.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(transactions);
    }

    private static TransactionRequest Request(string description = "Groceries run", decimal amount = 50m,
        string type = "Expense", string? category = "Groceries")
    {
        TransactionRequest request = new TransactionRequest
        {
            Date = new DateTime(2026, 11, 10),
            Amount = amount,
            Type = type,
            Category = category,
            Description = description
        };

        return request;
    }

    [Fact]
    public async Task Create_NewTransaction_ReturnsSuccessWithId()
    {
        GivenStored();

        ServiceResult<TransactionResponse> result = await _service.CreateAsync(Request(), default);

        Assert.Equal(ServiceOutcome.Success, result.Outcome);
        Assert.Equal(42, result.Value!.Id);
        Assert.False(result.Value.HasReceipt);
    }

    [Fact]
    public async Task Create_SameDateAmountAndDescription_ReturnsDuplicate()
    {
        GivenStored(new Transaction { Id = 1, Date = new DateTime(2026, 11, 10, 15, 0, 0), Amount = 50m, Description = "  GROCERIES RUN " });

        ServiceResult<TransactionResponse> result = await _service.CreateAsync(Request(), default);

        Assert.Equal(ServiceOutcome.Duplicate, result.Outcome);
        _repository.Verify(r =>
            r.AddAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_Income_DropsCategory()
    {
        GivenStored();

        ServiceResult<TransactionResponse> result = await _service.CreateAsync(Request(type: "Income", category: "Groceries"), default);

        Assert.Null(result.Value!.Category);
    }

    [Fact]
    public async Task Update_MissingTransaction_ReturnsNotFound()
    {
        GivenStored();

        Assert.Equal(ServiceOutcome.NotFound, await _service.UpdateAsync(5, Request(), default));
    }

    [Fact]
    public async Task Update_UnchangedTransaction_IsNotItsOwnDuplicate()
    {
        GivenStored(new Transaction { Id = 5, Date = new DateTime(2026, 11, 10), Amount = 50m, Description = "Groceries run" });
        _repository.Setup(r =>
                r.UpdateAsync(5, It.IsAny<Transaction>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        Assert.Equal(ServiceOutcome.Success, await _service.UpdateAsync(5, Request(), default));
    }

    [Fact]
    public async Task Delete_ExistingTransaction_AlsoDeletesItsReceipt()
    {
        _repository.Setup(r =>
                r.DeleteAsync(5, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        ServiceOutcome outcome = await _service.DeleteAsync(5, default);

        Assert.Equal(ServiceOutcome.Success, outcome);
        _receipts.Verify(s =>
            s.Delete(5), Times.Once);
    }

    [Fact]
    public async Task Delete_MissingTransaction_ReturnsNotFoundAndLeavesReceipts()
    {
        _repository.Setup(r =>
                r.DeleteAsync(5, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        Assert.Equal(ServiceOutcome.NotFound, await _service.DeleteAsync(5, default));
        _receipts.Verify(s =>
            s.Delete(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task GetAll_FiltersByTypeIgnoringCase_NewestFirst()
    {
        GivenStored(
            new Transaction { Id = 1, Type = "Expense", Date = new DateTime(2026, 1, 1), Description = "Old" },
            new Transaction { Id = 2, Type = "Income", Date = new DateTime(2026, 2, 1), Description = "Pay" },
            new Transaction { Id = 3, Type = "Expense", Date = new DateTime(2026, 3, 1), Description = "New" });

        IReadOnlyList<TransactionResponse> result = await _service.GetAllAsync("expense", null, default);

        Assert.Equal([3, 1], result.Select(t =>
            t.Id));
    }
}
