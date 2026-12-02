using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Application.Security;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Entities.Settings;

namespace UniversalPOS.Application.Settings;

/// <summary>
/// The invoice designer. Any signed-in user can read the template (the till needs it to print); only users with
/// Settings.ManageReceipt can change it, and every change is audited with the before and after values.
/// </summary>
public sealed class ReceiptTemplateService
{
    private readonly IReceiptTemplateRepository _templates;
    private readonly IAuditLogRepository _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CurrentUserSession _session;
    private readonly PermissionChecker _permissions;

    public ReceiptTemplateService(IReceiptTemplateRepository templates, IAuditLogRepository audit,
        IUnitOfWork unitOfWork, CurrentUserSession session, PermissionChecker permissions)
    {
        _templates = templates; _audit = audit; _unitOfWork = unitOfWork;
        _session = session; _permissions = permissions;
    }

    public bool CanDesign => _permissions.HasPermission(PermissionCodes.Settings.ManageReceipt);

    public Task<ReceiptTemplate> GetAsync()
    {
        if (!_session.IsAuthenticated || _session.UserId is null)
            throw new UnauthorizedAccessException("Sign in first.");
        return _templates.GetAsync();
    }

    public async Task SaveAsync(ReceiptTemplateValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (!_session.IsAuthenticated || _session.UserId is null)
            throw new UnauthorizedAccessException("Sign in first.");
        _permissions.DemandPermission(PermissionCodes.Settings.ManageReceipt);
        int userId = _session.UserId.Value;

        await _unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var template = await _templates.GetAsync();
            string before = Describe(template.ToValues());
            template.Configure(values, userId);
            await _audit.AddAsync(new AuditLog(userId, "Settings.Receipt", nameof(ReceiptTemplate), template.Id.ToString(),
                $"before[{before}] after[{Describe(template.ToValues())}]", null));
        });
    }

    /// <summary>The audit text keeps the picture out: only whether there is one and how big it is.</summary>
    private static string Describe(ReceiptTemplateValues v) =>
        (v with { LogoImage = null }) + $"; logoBytes={v.LogoImage?.Length ?? 0}";
}
