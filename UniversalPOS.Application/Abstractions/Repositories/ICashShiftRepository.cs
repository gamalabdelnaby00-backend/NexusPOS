using UniversalPOS.Domain.Entities;

namespace UniversalPOS.Application.Abstractions.Repositories;

public interface ICashShiftRepository
{
    Task<CashShift?> GetOpenShiftAsync(int userId, int terminalId);
    Task<bool> HasActiveShiftForUserAsync(int userId);
    Task<bool> HasActiveShiftForTerminalAsync(int terminalId);
    Task AddAsync(CashShift cashShift);

    Task<CashShift?> GetByIdAsync(int shiftId);

    Task<CashShift?> GetOpenShiftForUserAsync(int userId);

    Task AddCashMovementAsync(CashMovement movement);

    Task<decimal> GetNetCashMovementsAsync(int shiftId);

    Task SaveChangesAsync();
}
