using FiscApp.Models.Api;
using FiscApp.Services.Api;

namespace FiscApp.Tests.Helpers;

/// <summary>Short ways to build the values the API client returns.</summary>
public static class Api
{
    public static TransactionWriteDto Write(string description = "Coffee", decimal amount = 4.50m) =>
        new(new DateTime(2026, 11, 2), amount, "Expense", "Eating Out", description, null);

    public static TransactionDto Dto(int id, string description = "Coffee", decimal amount = 4.50m, bool hasReceipt = false) =>
        new(id, DateTime.UtcNow, new DateTime(2026, 11, 2), amount, "Expense", "Eating Out", description, null, hasReceipt);

    public static ApiResult<TransactionDto> Created(int id, string description = "Coffee") =>
        ApiResult<TransactionDto>.Success(201, Dto(id, description));

    public static ApiResult NoContent() => ApiResult.Success(204);

    public static ApiResult Status(int statusCode, string? title = null) =>
        ApiResult.Failure(statusCode, title is null ? null : new ApiProblem { Title = title });

    public static ApiResult<TransactionDto> CreateFailed(int statusCode, string? detail = null) =>
        ApiResult<TransactionDto>.Failure(statusCode, new ApiProblem { Detail = detail, Title = detail });
}
