using UniversalPOS.Domain.Entities.Settings;

namespace UniversalPOS.Application.Abstractions.Repositories;

public interface IReceiptTemplateRepository
{
    /// <summary>The single invoice template; created with defaults the first time it is read.</summary>
    Task<ReceiptTemplate> GetAsync();
    Task SaveChangesAsync();
}
