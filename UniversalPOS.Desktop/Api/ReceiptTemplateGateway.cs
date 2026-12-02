using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Settings;
using UniversalPOS.Domain.Entities.Settings;

namespace UniversalPOS.Desktop.Api;

/// <summary>What the invoice designer needs: read and save the template, from the database or from the API.</summary>
public interface IReceiptTemplateGateway
{
    Task<ReceiptTemplateValues> GetAsync();
    Task SaveAsync(ReceiptTemplateValues values);
}

public static class ReceiptTemplateGateways
{
    private static readonly ApiReceiptTemplateGateway FromApi = new();

    public static IReceiptTemplateGateway Current =>
        ApiMode.IsEnabled ? FromApi : new DirectReceiptTemplateGateway(App.Services.GetRequiredService<ReceiptTemplateService>());
}

public sealed class DirectReceiptTemplateGateway : IReceiptTemplateGateway
{
    private readonly ReceiptTemplateService _service;
    public DirectReceiptTemplateGateway(ReceiptTemplateService service) => _service = service;

    public async Task<ReceiptTemplateValues> GetAsync() => (await _service.GetAsync()).ToValues();
    public Task SaveAsync(ReceiptTemplateValues values) => _service.SaveAsync(values);
}

/// <summary>API mode: the server checks Settings.ManageReceipt, validates the values and writes the audit entry.</summary>
public sealed class ApiReceiptTemplateGateway : IReceiptTemplateGateway
{
    private static async Task<T> Run<T>(Func<Task<T>> call)
    {
        try { return await call().ConfigureAwait(false); }
        catch (ApiException ex) when (ex.Code == "RuleViolation") { throw new InvalidOperationException(ex.Message); }
        catch (ApiException ex) when (ex.Code == "InvalidArgument") { throw new ArgumentException(ex.Message); }
    }

    public async Task<ReceiptTemplateValues> GetAsync() =>
        await Run(() => ApiMode.Client.GetAsync<ReceiptTemplateValues>("api/settings/receipt")).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The invoice template could not be read.");

    public Task SaveAsync(ReceiptTemplateValues values) =>
        Run<object?>(async () => { await ApiMode.Client.PutAsync("api/settings/receipt", values).ConfigureAwait(false); return null; });
}
