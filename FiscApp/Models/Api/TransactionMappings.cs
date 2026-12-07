namespace FiscApp.Models.Api;

/// <summary>
/// Converts between the API's JSON shape (TransactionDto) and the app's Transaction model.
/// Same idea as TransactionMappings.cs in FiscApi: one place owns the translation.
/// </summary>
public static class TransactionMappings
{
    /// <summary>
    /// API -> app. The API stores a category as a plain name ("Groceries"); the app needs the
    /// BudgetCategory OBJECT, because budgets match on that reference. The caller supplies
    /// resolveCategory, which finds (or creates) the local category for a name.
    /// </summary>
    public static Transaction ToModel(this TransactionDto dto, Func<string, BudgetCategory?> resolveCategory)
    {
        TransactionType type = Enum.TryParse<TransactionType>(dto.Type, ignoreCase: true, out TransactionType parsed)
            ? parsed
            : TransactionType.Expense;

        Transaction transaction = new Transaction
        {
            Id = dto.Id,
            Date = dto.Date,
            Amount = dto.Amount,
            Type = type,
            // Income never has a category (the API enforces this too).
            Category = type == TransactionType.Expense && !string.IsNullOrWhiteSpace(dto.Category)
                ? resolveCategory(dto.Category)
                : null,
            Description = dto.Description,
            Notes = dto.Notes,
            HasReceipt = dto.HasReceipt
        };

        return transaction;
    }

    /// <summary>App -> API body for POST/PUT. Enum becomes its name, the category object becomes its name.</summary>
    public static TransactionWriteDto ToWriteDto(this Transaction transaction)
    {
        string? category = transaction.Type == TransactionType.Expense
            ? transaction.Category?.Name
            : null;

        TransactionWriteDto dto = new TransactionWriteDto(
            transaction.Date,
            transaction.Amount,
            transaction.Type.ToString(),
            category,
            transaction.Description,
            transaction.Notes);

        return dto;
    }
}
