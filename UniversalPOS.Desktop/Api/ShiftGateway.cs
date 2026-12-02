using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.CashManagement;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Desktop.Api;

/// <summary>What the shift screens need (start, list, close, settlements) and the check that the user has a valid open shift.</summary>
public interface IShiftGateway
{
    bool CanViewAll { get; }
    bool CanClose { get; }
    bool CanApproveDifference { get; }
    Task<ShiftScope> GetScopeAsync();
    Task<ShiftEmployeeInfo> LookupEmployeeAsync(string employeeCode);
    Task<StartShiftResult> StartAsync(string employeeCode, decimal openingCash);
    Task<IReadOnlyList<ShiftRow>> ListAsync(ShiftListFilter? filter = null);
    Task<IReadOnlyList<ShiftBranchOption>> ListBranchesAsync();
    Task ApproveDifferenceAsync(int shiftId);
    Task<IReadOnlyList<ShiftSettlementLine>> GetSettlementsAsync(int shiftId);
    Task<ShiftClosePreview> GetClosePreviewAsync(int shiftId);
    Task<ShiftCloseResult> CloseAsync(int shiftId, IReadOnlyDictionary<PaymentMethod, decimal> actuals, string? notes = null);
    /// <summary>The verified open shift of the signed-in user (also put on the session), or null.</summary>
    Task<int?> RestoreActiveShiftAsync();
}

public static class ShiftGateways
{
    private static readonly ApiShiftGateway FromApi = new();

    public static IShiftGateway Current => ApiMode.IsEnabled
        ? FromApi
        : new DirectShiftGateway(App.Services.GetRequiredService<ShiftService>(), App.Services.GetRequiredService<ActiveShiftService>());
}

public sealed class DirectShiftGateway : IShiftGateway
{
    private readonly ShiftService _service;
    private readonly ActiveShiftService _active;
    public DirectShiftGateway(ShiftService service, ActiveShiftService active) { _service = service; _active = active; }

    public bool CanViewAll => _service.CanViewAll;
    public bool CanClose => _service.CanClose;
    public bool CanApproveDifference => _service.CanApproveDifference;
    public Task<ShiftScope> GetScopeAsync() => _service.GetScopeAsync();
    public Task<ShiftEmployeeInfo> LookupEmployeeAsync(string employeeCode) => _service.LookupEmployeeAsync(employeeCode);
    public Task<StartShiftResult> StartAsync(string employeeCode, decimal openingCash) => _service.StartAsync(employeeCode, openingCash);
    public Task<IReadOnlyList<ShiftRow>> ListAsync(ShiftListFilter? filter = null) => _service.ListAsync(filter);
    public Task<IReadOnlyList<ShiftBranchOption>> ListBranchesAsync() => _service.ListBranchesAsync();
    public Task ApproveDifferenceAsync(int shiftId) => _service.ApproveDifferenceAsync(shiftId);
    public Task<IReadOnlyList<ShiftSettlementLine>> GetSettlementsAsync(int shiftId) => _service.GetSettlementsAsync(shiftId);
    public Task<ShiftClosePreview> GetClosePreviewAsync(int shiftId) => _service.GetClosePreviewAsync(shiftId);
    public Task<ShiftCloseResult> CloseAsync(int shiftId, IReadOnlyDictionary<PaymentMethod, decimal> actuals, string? notes = null) => _service.CloseAsync(shiftId, actuals, notes);
    public Task<int?> RestoreActiveShiftAsync() => _active.RestoreAsync();
}

/// <summary>
/// API mode. The server opens and closes shifts, works out the expected cash and the difference, and checks the permissions. The desktop only
/// keeps the session in step: a started shift becomes the session's shift, a closed one is cleared. Rule failures come back as the exceptions
/// the service throws, so the screens react exactly as in direct mode.
/// </summary>
public sealed class ApiShiftGateway : IShiftGateway
{
    // Every code the service can throw (read from its constants, so a new code is never missed).
    private static readonly HashSet<string> Codes = typeof(ShiftException)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f.IsLiteral && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToHashSet();

    private static CurrentUserSession Session => App.Services.GetRequiredService<CurrentUserSession>();
    private static bool Has(string code) => App.Services.GetRequiredService<PermissionChecker>().HasPermission(code);

    public bool CanViewAll => Has(PermissionCodes.Shifts.ViewAll);
    public bool CanClose => Has(PermissionCodes.Shifts.Close) || Has(PermissionCodes.Shifts.Reconcile);
    public bool CanApproveDifference => Has(PermissionCodes.Shifts.ApproveDifference);

    private sealed record ActiveShift(int? CashShiftId, int? TerminalId);

    private static async Task<T> Run<T>(Func<Task<T>> call)
    {
        try { return await call().ConfigureAwait(false); }
        catch (ApiException ex) when (Codes.Contains(ex.Code)) { throw new ShiftException(ex.Code, ex.Message); }
        catch (ApiException ex) when (ex.Code == "RuleViolation") { throw new InvalidOperationException(ex.Message); }
        catch (ApiException ex) when (ex.Code == "InvalidArgument") { throw new ArgumentException(ex.Message); }
    }

    private static Task RunVoid(Func<Task> call) => Run<object?>(async () => { await call().ConfigureAwait(false); return null; });

    public async Task<ShiftScope> GetScopeAsync() =>
        await Run(() => ApiMode.Client.GetAsync<ShiftScope>("api/shifts/scope")).ConfigureAwait(false) ?? new ShiftScope(false, null);

    public async Task<ShiftEmployeeInfo> LookupEmployeeAsync(string employeeCode) =>
        await Run(() => ApiMode.Client.GetAsync<ShiftEmployeeInfo>($"api/shifts/employee/{Uri.EscapeDataString(employeeCode)}")).ConfigureAwait(false)
        ?? throw new ShiftException(ShiftException.EmployeeNotFound, "The employee was not found.");

    public async Task<StartShiftResult> StartAsync(string employeeCode, decimal openingCash)
    {
        var result = await Run(() => ApiMode.Client.PostAsync<StartShiftResult>("api/shifts/start", new { employeeCode, openingCash })).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("The server returned no shift.");
        Session.SetActiveShift(result.ShiftId, result.TerminalId);   // the sale screens work against this shift
        return result;
    }

    public async Task<IReadOnlyList<ShiftRow>> ListAsync(ShiftListFilter? filter = null)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(filter?.EmployeeCode)) query.Add("employeeCode=" + Uri.EscapeDataString(filter!.EmployeeCode!.Trim()));
        if (filter?.BranchId is int branch) query.Add($"branchId={branch}");
        if (filter?.FromDate is DateTime from) query.Add("from=" + Uri.EscapeDataString(from.ToString("O")));
        if (filter?.ToDate is DateTime to) query.Add("to=" + Uri.EscapeDataString(to.ToString("O")));
        if (filter?.Status is { } status) query.Add($"status={status}");
        string path = "api/shifts" + (query.Count == 0 ? "" : "?" + string.Join("&", query));
        return await Run(() => ApiMode.Client.GetAsync<List<ShiftRow>>(path)).ConfigureAwait(false) ?? new List<ShiftRow>();
    }

    public async Task<IReadOnlyList<ShiftBranchOption>> ListBranchesAsync() =>
        await Run(() => ApiMode.Client.GetAsync<List<ShiftBranchOption>>("api/shifts/branches")).ConfigureAwait(false) ?? new List<ShiftBranchOption>();

    public Task ApproveDifferenceAsync(int shiftId) => RunVoid(() => ApiMode.Client.PostAsync($"api/shifts/{shiftId}/approve-difference"));

    public async Task<IReadOnlyList<ShiftSettlementLine>> GetSettlementsAsync(int shiftId) =>
        await Run(() => ApiMode.Client.GetAsync<List<ShiftSettlementLine>>($"api/shifts/{shiftId}/settlements")).ConfigureAwait(false) ?? new List<ShiftSettlementLine>();

    public async Task<ShiftClosePreview> GetClosePreviewAsync(int shiftId) =>
        await Run(() => ApiMode.Client.GetAsync<ShiftClosePreview>($"api/shifts/{shiftId}/close-preview")).ConfigureAwait(false)
        ?? throw new ShiftException(ShiftException.ShiftNotFound, "The shift was not found.");

    public async Task<ShiftCloseResult> CloseAsync(int shiftId, IReadOnlyDictionary<PaymentMethod, decimal> actuals, string? notes = null)
    {
        var result = await Run(() => ApiMode.Client.PostAsync<ShiftCloseResult>($"api/shifts/{shiftId}/settle", new { actuals, notes })).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("The server returned no result.");
        if (Session.CashShiftId == shiftId) Session.ClearActiveShift();
        return result;
    }

    public async Task<int?> RestoreActiveShiftAsync()
    {
        var active = await Run(() => ApiMode.Client.GetAsync<ActiveShift>("api/shifts/active")).ConfigureAwait(false);
        if (active?.CashShiftId is int shiftId && active.TerminalId is int terminalId)
        {
            Session.SetActiveShift(shiftId, terminalId);
            return shiftId;
        }
        if (Session.CashShiftId is not null) Session.ClearActiveShift();   // the server says there is no open shift
        return null;
    }
}
