using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Security;

namespace UniversalPOS.Application.CashManagement;

/// <summary>
/// Somebody else's shift can only be handled from the branches the user may see: everything for users who hold
/// Shifts.ViewAllBranches (the administrator included), otherwise only the branch of the user's own employee record.
/// </summary>
internal static class ShiftBranchGuard
{
    public static async Task EnsureAsync(IShiftManagementRepository? management, PermissionChecker permissions, int actorId, int shiftId)
    {
        if (management is null) return;   // the older call sites that have no branch lookup
        if (permissions.HasPermission(PermissionCodes.Shifts.ViewAllBranches)) return;

        var header = await management.GetHeaderAsync(shiftId) ?? throw new InvalidOperationException("Shift was not found.");
        int? mine = await management.GetBranchIdOfUserAsync(actorId);

        if (mine is null || header.BranchId != mine)
            throw new UnauthorizedAccessException("Permission denied: this shift belongs to another branch.");
    }
}
