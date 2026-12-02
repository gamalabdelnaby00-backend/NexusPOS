using UniversalPOS.Application.Batches;

namespace UniversalPOS.Application.Abstractions.Repositories;

public interface IExpiryReportRepository
{
    /// <summary>
    /// The batches that hold stock, earliest expiry first (no expiry last), with the product, batch and branch. Only the current
    /// branch unless <see cref="ExpiryQuery.AllBranches"/> is set.
    /// </summary>
    Task<IReadOnlyList<ExpiryStockRow>> ListAsync(ExpiryQuery query);
}
