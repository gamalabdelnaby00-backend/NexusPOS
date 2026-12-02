using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.CashManagement;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using Xunit;

namespace UniversalPOS.Tests;

public class ShiftServiceTests
{
    private const int CashierUser = 7;
    private const int CashierEmployee = 70;
    private const int OtherUser = 8;
    private const int Branch = 1;

    private sealed class FakeShiftManagement : IShiftManagementRepository
    {
        private readonly FakeCashShiftRepository _shifts;
        private int _sequence;

        public Dictionary<string, ShiftEmployeeInfo> Employees { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<int, int> UserToEmployee { get; } = new();
        public int? FreeTerminal { get; set; } = 1;
        public Dictionary<PaymentMethod, decimal> Sales { get; } = new();
        public Dictionary<PaymentMethod, decimal> Refunds { get; } = new();

        public FakeShiftManagement(FakeCashShiftRepository shifts) => _shifts = shifts;

        public Task<int> NextSequenceAsync(string sequenceName) => Task.FromResult(++_sequence);
        public Task<ShiftEmployeeInfo?> GetEmployeeByCodeAsync(string employeeCode) =>
            Task.FromResult(Employees.TryGetValue(employeeCode, out var e) ? e : null);
        public Task<int?> GetLinkedEmployeeIdAsync(int userId) =>
            Task.FromResult(UserToEmployee.TryGetValue(userId, out var id) ? (int?)id : null);
        public Dictionary<int, int?> BranchOfUser { get; } = new();
        public ShiftListFilter? LastFilter { get; private set; }
        public int? LastOnlyUser { get; private set; }
        public Task<int?> GetBranchIdOfUserAsync(int userId) => Task.FromResult(BranchOfUser.TryGetValue(userId, out var b) ? b : null);
        public Task<int?> PickFreeTerminalIdAsync() => Task.FromResult(FreeTerminal);

        public async Task<ShiftHeader?> GetHeaderAsync(int shiftId)
        {
            var shift = await _shifts.GetByIdAsync(shiftId);
            return shift is null ? null : new ShiftHeader(shift.Id, shift.ShiftNumber, shift.UserId, "E70", "Cashier One", "Cashier",
                shift.BranchId, "Main", shift.OpenedAtUtc, shift.OpeningFloat, shift.Status);
        }

        public Task<IReadOnlyDictionary<PaymentMethod, decimal>> GetSalesByMethodAsync(int shiftId) =>
            Task.FromResult<IReadOnlyDictionary<PaymentMethod, decimal>>(Sales);
        public Task<IReadOnlyDictionary<PaymentMethod, decimal>> GetRefundsByMethodAsync(int shiftId) =>
            Task.FromResult<IReadOnlyDictionary<PaymentMethod, decimal>>(Refunds);
        public Task<IReadOnlyList<ShiftSettlementLine>> GetSettlementsAsync(int shiftId) =>
            Task.FromResult<IReadOnlyList<ShiftSettlementLine>>(Array.Empty<ShiftSettlementLine>());
        public Task<IReadOnlyList<ShiftRow>> ListAsync(ShiftListFilter filter, int? onlyUserId)
        {
            LastFilter = filter; LastOnlyUser = onlyUserId;
            return Task.FromResult<IReadOnlyList<ShiftRow>>(Array.Empty<ShiftRow>());
        }
        public Task<IReadOnlyList<ShiftBranchOption>> ListBranchesAsync() =>
            Task.FromResult<IReadOnlyList<ShiftBranchOption>>(new List<ShiftBranchOption> { new(1, "Main"), new(2, "North") });
    }

    private sealed class Setup
    {
        public required ShiftService Service { get; init; }
        public required FakeCashShiftRepository Shifts { get; init; }
        public required FakeShiftManagement Repo { get; init; }
        public required CurrentUserSession Session { get; init; }
    }

    private static Setup NewSetup(int signedInUser = CashierUser, params string[] permissions)
    {
        var shifts = new FakeCashShiftRepository();
        var repo = new FakeShiftManagement(shifts);
        repo.Employees["E70"] = new ShiftEmployeeInfo(CashierEmployee, "E70", "Cashier One", "Cashier", Branch, "Main", true);
        repo.Employees["E80"] = new ShiftEmployeeInfo(80, "E80", "Cashier Two", "Cashier", Branch, "Main", true);
        repo.UserToEmployee[CashierUser] = CashierEmployee;

        var session = new CurrentUserSession();
        session.SignIn(signedInUser, $"user{signedInUser}", $"User {signedInUser}", new[] { "Cashier" },
            permissions.Length == 0 ? new[] { PermissionCodes.Shifts.Open, PermissionCodes.Shifts.Close, PermissionCodes.Shifts.ViewOwn } : permissions);

        return new Setup
        {
            Service = new ShiftService(repo, shifts, new FakeAuditLogRepository(), new FakeUnitOfWork(), session, new PermissionChecker(session)),
            Shifts = shifts, Repo = repo, Session = session
        };
    }

    private static CashShift OpenShift(Setup s, int userId = CashierUser, decimal opening = 100m) =>
        s.Shifts.Seed(CashShift.Start(userId, 1, opening, Branch, $"SH-TEST-{userId}", DateTime.UtcNow));

    // ------------------------------------------------------------------ start

    [Fact]
    public async Task A_cashier_can_only_use_the_code_of_the_employee_linked_to_his_account()
    {
        var s = NewSetup();

        var own = await s.Service.LookupEmployeeAsync("E70");
        var other = await Assert.ThrowsAsync<ShiftException>(() => s.Service.LookupEmployeeAsync("E80"));
        var unknown = await Assert.ThrowsAsync<ShiftException>(() => s.Service.LookupEmployeeAsync("NOPE"));

        Assert.Equal("Cashier One", own.FullName);
        Assert.Equal(ShiftException.EmployeeNotYours, other.Code);
        Assert.Equal(ShiftException.EmployeeNotFound, unknown.Code);
    }

    [Fact]
    public async Task An_account_without_an_employee_cannot_start_a_shift()
    {
        var s = NewSetup(signedInUser: OtherUser);

        var error = await Assert.ThrowsAsync<ShiftException>(() => s.Service.StartAsync("E70", 50m));

        Assert.Equal(ShiftException.AccountNotLinked, error.Code);
    }

    [Fact]
    public async Task Starting_a_shift_records_employee_branch_opening_cash_and_a_number()
    {
        var s = NewSetup();

        var result = await s.Service.StartAsync("e70", 250.50m);
        var shift = await s.Shifts.GetByIdAsync(result.ShiftId);

        Assert.StartsWith("SH-", result.ShiftNumber);
        Assert.EndsWith("-000001", result.ShiftNumber);
        Assert.Equal(CashierUser, shift!.UserId);
        Assert.Equal(Branch, shift.BranchId);
        Assert.Equal(250.50m, shift.OpeningFloat);
        Assert.Equal(CashShiftStatus.Open, shift.Status);
        Assert.Equal(result.ShiftId, s.Session.CashShiftId);
    }

    [Fact]
    public async Task A_cashier_with_an_open_shift_cannot_start_another()
    {
        var s = NewSetup();
        await s.Service.StartAsync("E70", 100m);

        var error = await Assert.ThrowsAsync<ShiftException>(() => s.Service.StartAsync("E70", 100m));

        Assert.Equal(ShiftException.AlreadyOpen, error.Code);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10.555)]
    public async Task The_opening_cash_must_not_be_negative_and_has_two_decimals_at_most(double amount)
    {
        var s = NewSetup();

        var error = await Assert.ThrowsAsync<ShiftException>(() => s.Service.StartAsync("E70", (decimal)amount));

        Assert.Equal(ShiftException.InvalidAmount, error.Code);
    }

    // ------------------------------------------------------------------ close

    [Fact]
    public async Task Matching_amounts_in_every_method_close_the_shift_with_no_difference()
    {
        var s = NewSetup();
        var shift = OpenShift(s, opening: 100m);
        s.Repo.Sales[PaymentMethod.Card] = 40m;

        var result = await s.Service.CloseAsync(shift.Id, new Dictionary<PaymentMethod, decimal>
        {
            [PaymentMethod.Cash] = 100m, [PaymentMethod.Card] = 40m
        });

        Assert.Equal(CashShiftStatus.Closed, result.Status);
        Assert.Equal(0m, result.TotalDifference);
        Assert.Equal(140m, result.ExpectedTotal);
        Assert.Equal(CashierUser, shift.ClosedByUserId);
        Assert.NotNull(shift.ClosedAtUtc);
    }

    [Fact]
    public async Task Each_method_is_compared_with_its_own_expected_amount()
    {
        var s = NewSetup();
        var shift = OpenShift(s, opening: 100m);
        s.Repo.Sales[PaymentMethod.Card] = 40m;

        // the cashier counts the 100 of cash correctly but hands in nothing for the card sales
        var result = await s.Service.CloseAsync(shift.Id, new Dictionary<PaymentMethod, decimal> { [PaymentMethod.Cash] = 100m });

        Assert.Equal(CashShiftStatus.PendingApproval, result.Status);
        Assert.Equal(0m, result.Lines.Single(l => l.Method == PaymentMethod.Cash).Difference);
        Assert.Equal(-40m, result.Lines.Single(l => l.Method == PaymentMethod.Card).Difference);
        Assert.Equal(-40m, result.TotalDifference);
    }

    [Fact]
    public async Task A_shortage_in_one_method_and_a_surplus_in_another_do_not_cancel_each_other()
    {
        var s = NewSetup();
        var shift = OpenShift(s, opening: 100m);
        s.Repo.Sales[PaymentMethod.Card] = 40m;

        var result = await s.Service.CloseAsync(shift.Id, new Dictionary<PaymentMethod, decimal>
        {
            [PaymentMethod.Cash] = 90m, [PaymentMethod.Card] = 50m
        });

        Assert.Equal(0m, result.TotalDifference);                       // -10 + 10
        Assert.Equal(CashShiftStatus.PendingApproval, result.Status);   // but the shift is not balanced
        var (shortage, surplus) = ShiftMath.Split(result.Lines.Select(l => l.Difference));
        Assert.Equal(ShiftOutcome.Mixed, ShiftMath.Classify(result.Status, shortage, surplus));
    }

    [Fact]
    public async Task Refunds_reduce_the_expected_amount_of_their_own_method()
    {
        var s = NewSetup();
        var shift = OpenShift(s, opening: 100m);
        s.Repo.Sales[PaymentMethod.Card] = 100m;
        s.Repo.Refunds[PaymentMethod.Card] = 30m;

        var preview = await s.Service.GetClosePreviewAsync(shift.Id);

        Assert.Equal(70m, preview.Methods.Single(m => m.Method == PaymentMethod.Card).Expected);
    }

    [Fact]
    public async Task A_shift_cannot_be_closed_twice()
    {
        var s = NewSetup();
        var shift = OpenShift(s);
        var amounts = new Dictionary<PaymentMethod, decimal> { [PaymentMethod.Cash] = 100m };
        await s.Service.CloseAsync(shift.Id, amounts);

        var error = await Assert.ThrowsAsync<ShiftException>(() => s.Service.CloseAsync(shift.Id, amounts));

        Assert.Equal(ShiftException.NotOpen, error.Code);
    }

    [Fact]
    public async Task A_closed_shift_leaves_the_session()
    {
        var s = NewSetup();
        var started = await s.Service.StartAsync("E70", 100m);

        await s.Service.CloseAsync(started.ShiftId, new Dictionary<PaymentMethod, decimal> { [PaymentMethod.Cash] = 100m });

        Assert.Null(s.Session.CashShiftId);
    }

    [Fact]
    public async Task A_cashier_cannot_close_the_shift_of_another_user()
    {
        var s = NewSetup();
        var otherShift = OpenShift(s, userId: OtherUser);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            s.Service.CloseAsync(otherShift.Id, new Dictionary<PaymentMethod, decimal> { [PaymentMethod.Cash] = 100m }));
    }

    [Fact]
    public async Task Cash_counted_cannot_be_negative()
    {
        var s = NewSetup();
        var shift = OpenShift(s);

        var error = await Assert.ThrowsAsync<ShiftException>(() =>
            s.Service.CloseAsync(shift.Id, new Dictionary<PaymentMethod, decimal> { [PaymentMethod.Cash] = -5m }));

        Assert.Equal(ShiftException.InvalidAmount, error.Code);
    }

    [Fact]
    public async Task The_expected_amounts_stay_hidden_from_a_cashier_who_may_not_see_them()
    {
        var s = NewSetup();
        var shift = OpenShift(s);

        var preview = await s.Service.GetClosePreviewAsync(shift.Id);

        Assert.False(preview.ShowExpected);
    }

    // ------------------------------------------------------------------ the pure accounting

    [Fact]
    public void Expected_cash_is_the_opening_cash_plus_the_drawer_movements_and_other_methods_are_sales_minus_refunds()
    {
        var lines = ShiftMath.Calculate(200m, 75m,
            new Dictionary<PaymentMethod, decimal> { [PaymentMethod.Cash] = 500m, [PaymentMethod.InstaPay] = 90m },
            new Dictionary<PaymentMethod, decimal> { [PaymentMethod.InstaPay] = 10m });

        Assert.Equal(275m, lines.Single(l => l.Method == PaymentMethod.Cash).Expected);          // 200 + 75: the sales are already in the movements
        Assert.Equal(80m, lines.Single(l => l.Method == PaymentMethod.InstaPay).Expected);
        Assert.Equal(0m, lines.Single(l => l.Method == PaymentMethod.BankTransfer).Expected);
    }

    [Theory]
    [InlineData(0, 0, ShiftOutcome.Balanced)]
    [InlineData(5, 0, ShiftOutcome.Shortage)]
    [InlineData(0, 7, ShiftOutcome.Surplus)]
    [InlineData(5, 7, ShiftOutcome.Mixed)]
    public void The_outcome_of_a_closed_shift_follows_its_shortage_and_surplus(double shortage, double surplus, ShiftOutcome expected)
    {
        Assert.Equal(expected, ShiftMath.Classify(CashShiftStatus.PendingApproval, (decimal)shortage, (decimal)surplus));
        Assert.Equal(ShiftOutcome.Open, ShiftMath.Classify(CashShiftStatus.Open, 5m, 5m));
    }

    // ------------------------------------------------------------------ branch scope of the managers

    private static readonly string[] ManagerPermissions =
    {
        PermissionCodes.Shifts.ViewOwn, PermissionCodes.Shifts.ViewAll, PermissionCodes.Shifts.Close, PermissionCodes.Shifts.Reconcile
    };

    [Fact]
    public async Task Whoever_may_see_all_branches_gets_the_filter_he_asked_for()
    {
        var s = NewSetup(CashierUser, ManagerPermissions.Append(PermissionCodes.Shifts.ViewAllBranches).ToArray());

        await s.Service.ListAsync(new ShiftListFilter(EmployeeCode: "E70", BranchId: 2));

        Assert.Equal(2, s.Repo.LastFilter!.BranchId);
        Assert.Equal("E70", s.Repo.LastFilter.EmployeeCode);
        Assert.Null(s.Repo.LastOnlyUser);
    }

    [Fact]
    public async Task A_branch_manager_sees_only_his_own_branch_whatever_branch_he_asks_for()
    {
        var s = NewSetup(CashierUser, ManagerPermissions);
        s.Repo.BranchOfUser[CashierUser] = 1;

        await s.Service.ListAsync(new ShiftListFilter(BranchId: 2));

        Assert.Equal(1, s.Repo.LastFilter!.BranchId);   // the request for branch 2 is overridden
        Assert.Null(s.Repo.LastOnlyUser);
    }

    [Fact]
    public async Task A_manager_without_a_branch_sees_only_his_own_shifts()
    {
        var s = NewSetup(CashierUser, ManagerPermissions);

        await s.Service.ListAsync(new ShiftListFilter(EmployeeCode: "E999"));

        Assert.Equal(CashierUser, s.Repo.LastOnlyUser);
        Assert.Null(s.Repo.LastFilter!.EmployeeCode);
    }

    [Fact]
    public async Task The_branch_list_of_a_branch_manager_holds_only_his_branch()
    {
        var s = NewSetup(CashierUser, ManagerPermissions);
        s.Repo.BranchOfUser[CashierUser] = 1;

        var branches = await s.Service.ListBranchesAsync();

        Assert.Equal("Main", Assert.Single(branches).Name);
    }

    [Fact]
    public async Task A_branch_manager_cannot_close_a_shift_of_another_branch()
    {
        var s = NewSetup(CashierUser, ManagerPermissions);
        s.Repo.BranchOfUser[CashierUser] = 1;
        var other = s.Shifts.Seed(CashShift.Start(OtherUser, 1, 100m, branchId: 2, "SH-NORTH", DateTime.UtcNow));
        var sameBranch = s.Shifts.Seed(CashShift.Start(OtherUser + 1, 2, 100m, branchId: 1, "SH-MAIN", DateTime.UtcNow));
        var cash = new Dictionary<PaymentMethod, decimal> { [PaymentMethod.Cash] = 100m };

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => s.Service.CloseAsync(other.Id, cash));
        var closed = await s.Service.CloseAsync(sameBranch.Id, cash);

        Assert.Equal(CashShiftStatus.Closed, closed.Status);
    }
}
