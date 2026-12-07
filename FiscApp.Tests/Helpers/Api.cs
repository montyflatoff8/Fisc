using FiscApp.Models.Api;
using FiscApp.Services.Api;

namespace FiscApp.Tests.Helpers;

/// <summary>Short ways to build the values the API client returns.</summary>
public static class Api
{
    public static TransactionWriteDto Write(string description = "Coffee", decimal amount = 4.50m)
    {
        TransactionWriteDto dto = new TransactionWriteDto(new DateTime(2026, 11, 2), amount, "Expense", "Eating Out", description, null);

        return dto;
    }

    public static TransactionDto Dto(int id, string description = "Coffee", decimal amount = 4.50m, bool hasReceipt = false)
    {
        TransactionDto dto = new TransactionDto(id, DateTime.UtcNow, new DateTime(2026, 11, 2), amount, "Expense", "Eating Out",
            description, null, hasReceipt);

        return dto;
    }

    public static ApiResult<TransactionDto> Created(int id, string description = "Coffee")
    {
        ApiResult<TransactionDto> result = ApiResult<TransactionDto>.Success(201, Dto(id, description));

        return result;
    }

    public static ApiResult NoContent()
    {
        ApiResult result = ApiResult.Success(204);

        return result;
    }

    public static ApiResult Status(int statusCode, string? title = null)
    {
        ApiProblem? problem = title is null
            ? null
            : new ApiProblem { Title = title };
        ApiResult result = ApiResult.Failure(statusCode, problem);

        return result;
    }

    public static ApiResult<TransactionDto> CreateFailed(int statusCode, string? detail = null)
    {
        ApiResult<TransactionDto> result = ApiResult<TransactionDto>.Failure(statusCode, new ApiProblem { Detail = detail, Title = detail });

        return result;
    }
}
