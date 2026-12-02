using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.CashManagement;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using Xunit;

namespace UniversalPOS.Tests;

/// <summary>Shift controls: who may touch whose shift (by branch), and no closing over amounts that were never settled.</summary>
public sealed class ShiftControlsTests
{
    private sealed class Management : IShiftManagementRepository
    {
        public Dictionary<int, ShiftHeader> Headers { get; } = new();
        public Dictionary<int, int?> UserBranches { get; } = new();
        public Dictionary<PaymentMethod, decimal> Sales { get; } = new();
        public Dictionary<PaymentMethod, decimal> Refunds { get; } = new();

        public Task<ShiftHeader?> GetHeaderAsync(int shiftId) => Task.FromResult(Headers.GetValueOrDefault(shiftId));
        public Task<int?> GetBranchIdOfUserAsync(int userId) => Task.FromResult(UserBranches.GetValueOrDefault(userId));
        public Task<IReadOnlyDictionary<PaymentMethod, decimal>> GetSalesByMethodAsync(int shiftId) => Task.FromResult<IReadOnlyDictionary<PaymentMethod, decimal>>(Sales);
        public Task<IReadOnlyDictionary<PaymentMethod, decimal>> GetRefundsByMethodAsync(int shiftId) => Task.FromResult<IReadOnlyDictionary<PaymentMethod, decimal>>(Refunds);

        public Task<int> NextSequenceAsync(string sequenceName) => throw new NotSupportedException();
        public Task<ShiftEmployeeInfo?> GetEmployeeByCodeAsync(string employeeCode) => throw new NotSupportedException();
        public Task<int?> GetLinkedEmployeeIdAsync(int userId) => throw new NotSupportedException();
        public Task<int?> PickFreeTerminalIdAsync() => throw new NotSupportedException();
        public Task<IReadOnlyList<ShiftSettlementLine>> GetSettlementsAsync(int shiftId) => throw new NotSupportedException();
        public Task<IReadOnlyList<ShiftRow>> ListAsync(ShiftListFilter filter, int? onlyUserId) => throw new NotSupportedException();
        public Task<IReadOnlyList<ShiftBranchOption>> ListBranchesAsync() => throw new NotSupportedException();
    }

    private sealed class Rig
    {
        public FakeCashShiftRepository Shifts { get; } = new();
        public Management Management { get; } = new();
        public CashShift OwnerShift { get; }
        public CurrentUserSession Session { get; } = new();
        public RegisterCashMovementService Movements { get; }
        public CloseCashShiftService Close { get; }

        /// <summary>The shift belongs to user 7 in branch 1; the signed-in user is 9, a manager of branch <paramref name="managerBranch"/>.</summary>
        public Rig(int? managerBranch, params string[] extraPermissions)
        {
            OwnerShift = Shifts.Seed(new CashShift(7, 1, 100m));
            Management.Headers[OwnerShift.Id] = new ShiftHeader(OwnerShift.Id, "SH-1", 7, "E7", "Cashier", "Cashier", 1, "Main",
                DateTime.UtcNow, 100m, CashShiftStatus.Open);
            Management.UserBranches[9] = managerBranch;

            var permissions = new List<string> { PermissionCodes.CashMovements.ViewAll, PermissionCodes.CashMovements.AddOut, PermissionCodes.CashMovements.AddIn,
                PermissionCodes.Shifts.Reconcile };
            permissions.AddRange(extraPermissions);
            Session.SignIn(9, "manager", "Manager", new[] { "Manager" }, permissions.ToArray());
            var checker = new PermissionChecker(Session);

            Movements = new RegisterCashMovementService(Shifts, new FakeAuditLogRepository(), new FakeUnitOfWork(), Session, checker, Management);
            Close = new CloseCashShiftService(Shifts, new FakeAuditLogRepository(), new FakeUnitOfWork(), Session, checker, Management);
        }
    }

    // ------------------------------------------------------------ manual cash movements

    [Fact]
    public async Task Movement_OnAShiftOfAnotherBranch_IsRefused()
    {
        var rig = new Rig(managerBranch: 2);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => rig.Movements.ExecuteAsync(rig.OwnerShift.Id, CashMovementType.Expense, 20m, "Cleaning", false));

        Assert.Empty(rig.Shifts.Movements);
    }

    [Fact]
    public async Task Movement_OnAShiftOfTheSameBranch_IsAllowed()
    {
        var rig = new Rig(managerBranch: 1);

        await rig.Movements.ExecuteAsync(rig.OwnerShift.Id, CashMovementType.Expense, 20m, "Cleaning", false);

        Assert.Single(rig.Shifts.Movements);
    }

    [Fact]
    public async Task Movement_OnAnyBranch_IsAllowedWithTheAllBranchesPermission()
    {
        var rig = new Rig(managerBranch: 2, PermissionCodes.Shifts.ViewAllBranches);

        await rig.Movements.ExecuteAsync(rig.OwnerShift.Id, CashMovementType.Expense, 20m, "Cleaning", false);

        Assert.Single(rig.Shifts.Movements);
    }

    [Fact]
    public async Task Movement_OnAShiftOfAnotherUser_WithoutAnyBranch_IsRefused()
    {
        var rig = new Rig(managerBranch: null);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => rig.Movements.ExecuteAsync(rig.OwnerShift.Id, CashMovementType.CashIn, 20m, "Top up", true));
    }

    [Fact]
    public async Task Movement_OnAClosedShift_IsRefused()
    {
        var rig = new Rig(managerBranch: 1);
        rig.OwnerShift.RequestClose(100m, 100m);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => rig.Movements.ExecuteAsync(rig.OwnerShift.Id, CashMovementType.Expense, 20m, "Late", false));

        Assert.Empty(rig.Shifts.Movements);
    }

    // ------------------------------------------------------------ closing with the older cash-only screen

    [Fact]
    public async Task OlderClose_AShiftOfAnotherBranch_IsRefused()
    {
        var rig = new Rig(managerBranch: 2);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => rig.Close.ExecuteAsync(rig.OwnerShift.Id, 100m));

        Assert.Equal(CashShiftStatus.Open, rig.OwnerShift.Status);
    }

    [Fact]
    public async Task OlderClose_ACashOnlyShift_ClosesAsBefore()
    {
        var rig = new Rig(managerBranch: 1);

        var result = await rig.Close.ExecuteAsync(rig.OwnerShift.Id, 100m);

        Assert.Equal(CashShiftStatus.Closed, result.Status);
        Assert.Equal(0m, result.Difference);
    }

    [Fact]
    public async Task OlderClose_WhenTheShiftAlsoSoldByCard_IsRefusedUntilEachMethodIsSettled()
    {
        var rig = new Rig(managerBranch: 1);
        rig.Management.Sales[PaymentMethod.Card] = 250m;

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Close.ExecuteAsync(rig.OwnerShift.Id, 100m));

        Assert.Equal(CashShiftStatus.Open, rig.OwnerShift.Status);
    }

    [Fact]
    public async Task OlderClose_CardSalesFullyRefunded_DoNotBlockIt()
    {
        var rig = new Rig(managerBranch: 1);
        rig.Management.Sales[PaymentMethod.Card] = 250m;
        rig.Management.Refunds[PaymentMethod.Card] = 250m;

        var result = await rig.Close.ExecuteAsync(rig.OwnerShift.Id, 100m);

        Assert.Equal(CashShiftStatus.Closed, result.Status);
    }

    [Fact]
    public async Task OlderClose_Twice_IsRefusedTheSecondTime()
    {
        var rig = new Rig(managerBranch: 1);
        await rig.Close.ExecuteAsync(rig.OwnerShift.Id, 100m);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Close.ExecuteAsync(rig.OwnerShift.Id, 100m));

        Assert.Equal(ServiceErrors.ShiftNotOpen, ServiceErrors.GetCode(ex));
    }
}
