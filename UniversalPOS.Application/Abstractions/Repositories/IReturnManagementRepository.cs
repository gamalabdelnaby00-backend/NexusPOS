using UniversalPOS.Application.SalesReturns;

namespace UniversalPOS.Application.Abstractions.Repositories;

/// <summary>Reads behind the return screen. Writing the return itself goes through ISaleReturnRepository.</summary>
public interface IReturnManagementRepository
{
    Task<int> NextSequenceAsync(string sequenceName);

    /// <summary>The invoice with its lines, payments, what was already returned and refunded; null when it does not exist.</summary>
    Task<ReturnableSale?> GetSaleForReturnAsync(int saleId);

    /// <summary>The return already made with this operation id, if any (a repeated confirmation).</summary>
    Task<SaleReturnResult?> FindByOperationAsync(Guid operationId);

    Task<ReturnUserBranch?> GetUserBranchAsync(int userId);

    Task<string?> GetShiftNumberAsync(int shiftId);
}
