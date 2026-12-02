using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Security;
using UniversalPOS.Application.Suppliers;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Application.CashManagement;

/// <summary>
/// Starting, listing and closing shifts. A shift is started by the employee linked to the signed-in account (the code is
/// checked, never trusted), and closed with the amounts counted for every payment method; each method is compared only with
/// its own expected amount. Everything that changes data runs in one transaction.
/// </summary>
public sealed class ShiftService
{
    public const string DefaultTerminalCode = "POS-01";

    private readonly IShiftManagementRepository _repo;
    private readonly ICashShiftRepository _shifts;
    private readonly IAuditLogRepository _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CurrentUserSession _session;
    private readonly PermissionChecker _permissions;
    private readonly TimeProvider _time;
    private readonly ApproveShiftDifferenceService? _approve;

    public ShiftService(IShiftManagementRepository repo, ICashShiftRepository shifts, IAuditLogRepository audit,
        IUnitOfWork unitOfWork, CurrentUserSession session, PermissionChecker permissions, TimeProvider? time = null,
        ApproveShiftDifferenceService? approve = null)
    {
        _repo = repo; _shifts = shifts; _audit = audit; _unitOfWork = unitOfWork;
        _session = session; _permissions = permissions; _time = time ?? TimeProvider.System; _approve = approve;
    }

    private DateTime UtcNow => _time.GetUtcNow().UtcDateTime;

    private int RequireUser() => _session.UserId ?? throw new UnauthorizedAccessException("Sign in first.");

    public bool CanViewAll => _permissions.HasPermission(PermissionCodes.Shifts.ViewAll);
    public bool CanClose => _permissions.HasPermission(PermissionCodes.Shifts.Close) || _permissions.HasPermission(PermissionCodes.Shifts.Reconcile);
    public bool CanApproveDifference => _permissions.HasPermission(PermissionCodes.Shifts.ApproveDifference);

    // ------------------------------------------------------------------ branch scope

    /// <summary>
    /// Which branches the signed-in user may see shifts of. Admin and whoever holds Shifts.ViewAllBranches see all of them; everybody
    /// else sees only the branch of his own employee record (and nothing beyond his own shifts if he has no branch).
    /// </summary>
    public async Task<ShiftScope> GetScopeAsync()
    {
        int userId = RequireUser();
        if (_permissions.HasPermission(PermissionCodes.Shifts.ViewAllBranches)) return new ShiftScope(true, null);
        return new ShiftScope(false, await _repo.GetBranchIdOfUserAsync(userId));
    }

    // ------------------------------------------------------------------ start

    /// <summary>
    /// The employee behind a code, only when that employee is the one linked to the signed-in account: nobody can open a shift
    /// in another employee's name. Throws a <see cref="ShiftException"/> that says what is wrong.
    /// </summary>
    public async Task<ShiftEmployeeInfo> LookupEmployeeAsync(string employeeCode)
    {
        int userId = RequireUser();
        string code = SupplierValidator.NormalizeDigits(employeeCode).Trim();
        if (code.Length == 0)
            throw new ShiftException(ShiftException.EmployeeNotFound, "Enter the employee code.");

        int linked = await _repo.GetLinkedEmployeeIdAsync(userId)
            ?? throw new ShiftException(ShiftException.AccountNotLinked, "This account is not linked to an employee.");

        var employee = await _repo.GetEmployeeByCodeAsync(code)
            ?? throw new ShiftException(ShiftException.EmployeeNotFound, "No employee has this code.");

        if (employee.EmployeeId != linked)
            throw new ShiftException(ShiftException.EmployeeNotYours, "This code belongs to another employee.");
        if (!employee.IsActive)
            throw new ShiftException(ShiftException.EmployeeInactive, "The employee is not active.");

        return employee;
    }

    /// <summary>Starts the shift of the signed-in cashier with the opening cash he counted. One open shift per cashier.</summary>
    public async Task<StartShiftResult> StartAsync(string employeeCode, decimal openingCash)
    {
        int userId = RequireUser();
        _permissions.DemandPermission(PermissionCodes.Shifts.Open);

        if (openingCash < 0m || decimal.Round(openingCash, 2) != openingCash)
            throw new ShiftException(ShiftException.InvalidAmount, "Opening cash must be zero or more with at most two decimal places.");

        var employee = await LookupEmployeeAsync(employeeCode);
        StartShiftResult? result = null;

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            if (await _shifts.HasActiveShiftForUserAsync(userId))
                throw new ShiftException(ShiftException.AlreadyOpen, "You already have an open shift.");

            int terminalId = await _repo.PickFreeTerminalIdAsync()
                ?? throw new ShiftException(ShiftException.NoTerminal, "There is no free POS terminal.");

            DateTime now = UtcNow;
            int year = _time.GetLocalNow().Year;
            int sequence = await _repo.NextSequenceAsync($"Shift-{year}");
            string number = $"SH-{year}-{sequence:D6}";

            var shift = CashShift.Start(userId, terminalId, openingCash, employee.BranchId, number, now);
            await _shifts.AddAsync(shift);

            await _audit.AddAsync(new AuditLog(userId, "Shift.Start", nameof(CashShift), shift.Id.ToString(),
                $"number={number}; employee={employee.Code}; branch={employee.BranchId}; opening={openingCash}", null));

            result = new StartShiftResult(shift.Id, terminalId, number, employee.BranchId);
        });

        _session.SetActiveShift(result!.ShiftId, result.TerminalId);
        return result;
    }

    // ------------------------------------------------------------------ list

    /// <summary>A cashier sees only his own shifts; whoever may view all shifts sees everybody's, filtered as asked.</summary>
    public async Task<IReadOnlyList<ShiftRow>> ListAsync(ShiftListFilter? filter = null)
    {
        int userId = RequireUser();
        filter ??= new ShiftListFilter();

        if (CanViewAll)
        {
            var scope = await GetScopeAsync();
            if (scope.AllBranches) return await _repo.ListAsync(filter, null);

            // a manager of one branch sees that branch only, whatever branch the filter asks for
            if (scope.BranchId is int branchId) return await _repo.ListAsync(filter with { BranchId = branchId }, null);

            // no branch to limit him to: his own shifts only
            return await _repo.ListAsync(filter with { EmployeeCode = null }, userId);
        }

        _permissions.DemandPermission(PermissionCodes.Shifts.ViewOwn);
        return await _repo.ListAsync(filter with { EmployeeCode = null }, userId);
    }

    /// <summary>The branches the signed-in user may filter by (a single one for a branch manager).</summary>
    public async Task<IReadOnlyList<ShiftBranchOption>> ListBranchesAsync()
    {
        var all = await _repo.ListBranchesAsync();
        if (!CanViewAll) return all;
        var scope = await GetScopeAsync();
        if (scope.AllBranches) return all;
        return all.Where(b => b.Id == scope.BranchId).ToList();
    }

    /// <summary>Approves the difference of a closed shift (by somebody other than the cashier), within the branches he may see.</summary>
    public async Task ApproveDifferenceAsync(int shiftId)
    {
        RequireUser();
        _permissions.DemandPermission(PermissionCodes.Shifts.ApproveDifference);
        if (_approve is null) throw new InvalidOperationException("The approval service is not available.");

        var header = await _repo.GetHeaderAsync(shiftId)
            ?? throw new ShiftException(ShiftException.ShiftNotFound, "The shift was not found.");
        var scope = await GetScopeAsync();
        if (!scope.AllBranches && (scope.BranchId is null || header.BranchId != scope.BranchId))
            throw new UnauthorizedAccessException("Permission denied: this shift belongs to another branch.");

        await _approve.ExecuteAsync(shiftId);
    }

    /// <summary>The per-method settlement of a closed shift (expected, counted, difference).</summary>
    public async Task<IReadOnlyList<ShiftSettlementLine>> GetSettlementsAsync(int shiftId)
    {
        RequireUser();
        var header = await _repo.GetHeaderAsync(shiftId)
            ?? throw new ShiftException(ShiftException.ShiftNotFound, "The shift was not found.");
        await DemandAccessAsync(header);
        return await _repo.GetSettlementsAsync(shiftId);
    }

    // ------------------------------------------------------------------ close

    /// <summary>Own shift: Close. Somebody else's shift: Reconcile, and only within the branches he may see.</summary>
    private async Task DemandAccessAsync(ShiftHeader header)
    {
        int actor = RequireUser();
        _permissions.DemandPermission(header.UserId == actor ? PermissionCodes.Shifts.Close : PermissionCodes.Shifts.Reconcile);
        if (header.UserId == actor) return;

        var scope = await GetScopeAsync();
        if (!scope.AllBranches && (scope.BranchId is null || header.BranchId != scope.BranchId))
            throw new UnauthorizedAccessException("Permission denied: this shift belongs to another branch.");
    }

    private async Task<IReadOnlyList<ShiftMethodLine>> CalculateAsync(ShiftHeader header)
    {
        decimal net = await _shifts.GetNetCashMovementsAsync(header.ShiftId);
        var sales = await _repo.GetSalesByMethodAsync(header.ShiftId);
        var refunds = await _repo.GetRefundsByMethodAsync(header.ShiftId);
        return ShiftMath.Calculate(header.OpeningFloat, net, sales, refunds);
    }

    /// <summary>The data of the close screen. The expected amounts are hidden (blind count) from users without the permission to see them.</summary>
    public async Task<ShiftClosePreview> GetClosePreviewAsync(int shiftId)
    {
        RequireUser();
        var header = await _repo.GetHeaderAsync(shiftId)
            ?? throw new ShiftException(ShiftException.ShiftNotFound, "The shift was not found.");
        await DemandAccessAsync(header);

        var methods = await CalculateAsync(header);
        bool showExpected = _permissions.HasPermission(PermissionCodes.Shifts.ViewExpectedCash);
        return new ShiftClosePreview(header, methods.Sum(m => m.Sales), methods, showExpected);
    }

    /// <summary>
    /// Closes the shift with the amounts counted for each method (a missing method counts as zero). The expected amounts are
    /// calculated here, from the shift's own sales, refunds and drawer movements, never from the screen.
    /// </summary>
    public async Task<ShiftCloseResult> CloseAsync(int shiftId, IReadOnlyDictionary<PaymentMethod, decimal> actuals, string? notes = null)
    {
        int actor = RequireUser();
        ArgumentNullException.ThrowIfNull(actuals);
        foreach (var (method, amount) in actuals)
        {
            if (decimal.Round(amount, 2) != amount || Math.Abs(amount) > 1_000_000_000m || (method == PaymentMethod.Cash && amount < 0m))
                throw new ShiftException(ShiftException.InvalidAmount, "Amounts must have at most two decimal places; cash cannot be negative.");
        }

        ShiftCloseResult? result = null;
        try
        {
            await _unitOfWork.ExecuteInTransactionAsync(async () =>
            {
                var header = await _repo.GetHeaderAsync(shiftId)
                    ?? throw new ShiftException(ShiftException.ShiftNotFound, "The shift was not found.");
                await DemandAccessAsync(header);

                var shift = await _shifts.GetByIdAsync(shiftId)
                    ?? throw new ShiftException(ShiftException.ShiftNotFound, "The shift was not found.");
                if (shift.Status != CashShiftStatus.Open)
                    throw new ShiftException(ShiftException.NotOpen, "Only an open shift can be closed.");

                var methods = await CalculateAsync(header);
                var cash = methods.First(m => m.Method == PaymentMethod.Cash);
                if (cash.Expected < 0m)
                    throw new ShiftException(ShiftException.NegativeExpected, "Expected cash cannot be negative; review the shift movements.");

                var lines = new List<CashShiftSettlement>();
                foreach (var line in methods)
                {
                    decimal actual = actuals.TryGetValue(line.Method, out var typed) ? typed : 0m;
                    decimal expected = decimal.Round(line.Expected, 2, MidpointRounding.AwayFromZero);
                    if (line.Method != PaymentMethod.Cash && expected == 0m && actual == 0m) continue;
                    lines.Add(new CashShiftSettlement(line.Method, expected, actual));
                }

                shift.CloseWithSettlements(actor, lines, notes, UtcNow);

                await _audit.AddAsync(new AuditLog(actor, "Shift.Close", nameof(CashShift), shift.Id.ToString(),
                    $"owner={shift.UserId}; expected={shift.ExpectedTotal}; actual={shift.ActualTotal}; difference={shift.TotalDifference}; status={shift.Status}", null));

                result = new ShiftCloseResult(shift.Id, shift.ShiftNumber ?? $"#{shift.Id}", shift.ExpectedTotal ?? 0m, shift.ActualTotal ?? 0m,
                    shift.TotalDifference ?? 0m, shift.Status,
                    lines.Select(l => new ShiftSettlementLine(l.Method, l.ExpectedAmount, l.ActualAmount, l.Difference)).ToList());
            });
        }
        catch (Exception ex) when (ex.GetType().Name == "DbUpdateConcurrencyException")
        {
            // somebody closed the same shift at the same moment
            throw new ConcurrencyConflictException(ex);
        }

        if (_session.CashShiftId == shiftId) _session.ClearActiveShift();
        return result!;
    }
}
