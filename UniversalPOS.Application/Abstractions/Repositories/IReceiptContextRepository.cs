namespace UniversalPOS.Application.Abstractions.Repositories;

/// <summary>The cashier's name and the branch of a sale (and how many branches the store has), for the printed invoice.</summary>
public sealed record ReceiptContext(string? CashierName, string? BranchName, int BranchCount);

public interface IReceiptContextRepository
{
    /// <summary>Null when the sale does not exist.</summary>
    Task<ReceiptContext?> GetAsync(int saleId);
}
