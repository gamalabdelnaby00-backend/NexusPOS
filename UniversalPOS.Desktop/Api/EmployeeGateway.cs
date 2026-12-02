using Microsoft.Extensions.DependencyInjection;
using System.IO;
using UniversalPOS.Application.Employees;
using UniversalPOS.Desktop.Views;

namespace UniversalPOS.Desktop.Api;

/// <summary>An employee as the editor fills its form.</summary>
public sealed record EmployeeDetails(string Code, string FullName, string Phone, string Email, string JobTitle, int? BranchId, int? DepartmentId,
    DateOnly HireDate, string? PhotoKey, bool IsActive);

/// <summary>What the employee editor needs (lists, load, create, update, photo), from the database or from the API.</summary>
public interface IEmployeeGateway
{
    Task<IReadOnlyList<BranchOption>> GetBranchesAsync();
    Task<IReadOnlyList<DepartmentOption>> GetDepartmentsAsync();
    Task<EmployeeDetails?> GetByCodeAsync(string employeeCode);
    Task<CreateEmployeeResult> CreateAsync(CreateEmployeeRequest request);
    Task<CreateEmployeeResult> UpdateAsync(string employeeCode, CreateEmployeeRequest request);
    /// <summary>Stores the picked picture and returns the key to put in the employee.</summary>
    Task<string> SavePhotoAsync(string sourcePath);
    Task DeletePhotoAsync(string? photoKey);
    /// <summary>The local file of a photo (fetched from the server first in API mode), or null.</summary>
    Task<string?> GetPhotoPathAsync(string? photoKey);
}

public static class EmployeeGateways
{
    private static readonly ApiEmployeeGateway FromApi = new();

    public static IEmployeeGateway Current =>
        ApiMode.IsEnabled ? FromApi : new DirectEmployeeGateway(App.Services.GetRequiredService<EmployeeService>());
}

public sealed class DirectEmployeeGateway : IEmployeeGateway
{
    private readonly EmployeeService _service;
    public DirectEmployeeGateway(EmployeeService service) => _service = service;

    public Task<IReadOnlyList<BranchOption>> GetBranchesAsync() => _service.GetBranchesAsync();
    public Task<IReadOnlyList<DepartmentOption>> GetDepartmentsAsync() => _service.GetDepartmentsAsync();

    public async Task<EmployeeDetails?> GetByCodeAsync(string employeeCode)
    {
        var e = await _service.GetByCodeAsync(employeeCode);
        return e is null ? null : new EmployeeDetails(e.Code, e.FullName, e.Phone, e.Email, e.JobTitle, e.BranchId, e.DepartmentId, e.HireDate, e.PhotoKey, e.IsActive);
    }

    public Task<CreateEmployeeResult> CreateAsync(CreateEmployeeRequest request) => _service.CreateAsync(request);
    public Task<CreateEmployeeResult> UpdateAsync(string employeeCode, CreateEmployeeRequest request) => _service.UpdateAsync(employeeCode, request);
    public Task<string> SavePhotoAsync(string sourcePath) => Task.FromResult(EmployeePhotoStore.Save(sourcePath));
    public Task DeletePhotoAsync(string? photoKey) { EmployeePhotoStore.Delete(photoKey); return Task.CompletedTask; }
    public Task<string?> GetPhotoPathAsync(string? photoKey) =>
        Task.FromResult(string.IsNullOrWhiteSpace(photoKey) ? null : EmployeePhotoStore.PathFor(photoKey));
}

/// <summary>API mode: the server applies validation, unique codes, permissions and audit; the photo lives on the server and is copied here once.</summary>
public sealed class ApiEmployeeGateway : IEmployeeGateway
{
    private sealed record PhotoAnswer(string PhotoKey);

    private static async Task<T> Run<T>(Func<Task<T>> call)
    {
        try { return await call().ConfigureAwait(false); }
        catch (ApiException ex) when (ex.Code == "RuleViolation") { throw new InvalidOperationException(ex.Message); }
        catch (ApiException ex) when (ex.Code == "InvalidArgument") { throw new ArgumentException(ex.Message); }
    }

    public async Task<IReadOnlyList<BranchOption>> GetBranchesAsync() =>
        await Run(() => ApiMode.Client.GetAsync<List<BranchOption>>("api/employees/branches")).ConfigureAwait(false) ?? new List<BranchOption>();

    public async Task<IReadOnlyList<DepartmentOption>> GetDepartmentsAsync() =>
        await Run(() => ApiMode.Client.GetAsync<List<DepartmentOption>>("api/employees/departments")).ConfigureAwait(false) ?? new List<DepartmentOption>();

    public async Task<EmployeeDetails?> GetByCodeAsync(string employeeCode)
    {
        try { return await ApiMode.Client.GetAsync<EmployeeDetails>($"api/employees/{Uri.EscapeDataString(employeeCode)}").ConfigureAwait(false); }
        catch (ApiException ex) when (ex.StatusCode == 404) { return null; }
    }

    public async Task<CreateEmployeeResult> CreateAsync(CreateEmployeeRequest request) =>
        await Run(() => ApiMode.Client.PostAsync<CreateEmployeeResult>("api/employees", request)).ConfigureAwait(false) ?? new CreateEmployeeResult();

    public async Task<CreateEmployeeResult> UpdateAsync(string employeeCode, CreateEmployeeRequest request) =>
        await Run(() => ApiMode.Client.PutAsync<CreateEmployeeResult>($"api/employees/{Uri.EscapeDataString(employeeCode)}", request)).ConfigureAwait(false)
        ?? new CreateEmployeeResult();

    public async Task<string> SavePhotoAsync(string sourcePath)
    {
        string contentType = Path.GetExtension(sourcePath).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            _ => throw new InvalidOperationException("Only PNG, JPG and WebP images are supported.")
        };
        var info = new FileInfo(sourcePath);
        if (!info.Exists || info.Length == 0) throw new InvalidOperationException("The selected image is empty or missing.");
        if (info.Length > EmployeePhotoStore.MaxBytes) throw new InvalidOperationException("The image exceeds the 5 MB limit.");

        using var stream = File.OpenRead(sourcePath);
        var answer = await ApiMode.Client.PostBytesAsync<PhotoAnswer>("api/employees/photo", stream, contentType).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("The server returned no photo key.");
        return answer.PhotoKey;
    }

    public async Task DeletePhotoAsync(string? photoKey)
    {
        if (string.IsNullOrWhiteSpace(photoKey)) return;
        try { await ApiMode.Client.DeleteAsync($"api/employees/photo/{Uri.EscapeDataString(photoKey)}").ConfigureAwait(false); }
        catch (Exception) { /* only clutter if it stays */ }
    }

    public async Task<string?> GetPhotoPathAsync(string? photoKey)
    {
        if (string.IsNullOrWhiteSpace(photoKey)) return null;
        await PrefetchAsync(new[] { photoKey }).ConfigureAwait(false);
        string path = EmployeePhotoStore.PathFor(photoKey);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Copies the photos that are not on this computer yet; a photo that cannot be fetched is simply not shown.</summary>
    public static async Task PrefetchAsync(IEnumerable<string?> photoKeys)
    {
        if (!ApiMode.IsEnabled) return;
        var missing = photoKeys.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct()
            .Where(k => !File.Exists(EmployeePhotoStore.PathFor(k!))).ToList();
        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(missing.Select(async key =>
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var bytes = await ApiMode.Client.GetBytesAsync($"api/employees/photo/{Uri.EscapeDataString(key!)}").ConfigureAwait(false);
                if (bytes is null) return;
                Directory.CreateDirectory(EmployeePhotoStore.Folder);
                await File.WriteAllBytesAsync(EmployeePhotoStore.PathFor(key!), bytes).ConfigureAwait(false);
            }
            catch (Exception) { /* no photo */ }
            finally { gate.Release(); }
        })).ConfigureAwait(false);
    }
}
