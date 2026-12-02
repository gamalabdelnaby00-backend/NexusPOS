using UniversalPOS.Application.CashManagement;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.Abstractions.Repositories;

/// <summary>Reads behind the start / close / list screens of the shifts. Writing the shift itself goes through ICashShiftRepository.</summary>
public interface IShiftManagementRepository
{
    Task<int> NextSequenceAsync(string sequenceName);

    Task<ShiftEmployeeInfo?> GetEmployeeByCodeAsync(string employeeCode);
    Task<int?> GetLinkedEmployeeIdAsync(int userId);

    /// <summary>The branch of the employee linked to the user (null when the account has no employee).</summary>
    Task<int?> GetBranchIdOfUserAsync(int userId);

    /// <summary>An active terminal that has no open shift (the default terminal first), or null.</summary>
    Task<int?> PickFreeTerminalIdAsync();

    Task<ShiftHeader?> GetHeaderAsync(int shiftId);
    Task<IReadOnlyDictionary<PaymentMethod, decimal>> GetSalesByMethodAsync(int shiftId);
    Task<IReadOnlyDictionary<PaymentMethod, decimal>> GetRefundsByMethodAsync(int shiftId);

    Task<IReadOnlyList<ShiftSettlementLine>> GetSettlementsAsync(int shiftId);

    Task<IReadOnlyList<ShiftRow>> ListAsync(ShiftListFilter filter, int? onlyUserId);
    Task<IReadOnlyList<ShiftBranchOption>> ListBranchesAsync();
}
