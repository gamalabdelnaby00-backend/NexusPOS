using UniversalPOS.Domain.Entities.Settings;

namespace UniversalPOS.Application.Abstractions.Repositories;

public interface ISystemSettingsRepository
{
    Task<SystemSetting> GetAsync();
    Task SaveChangesAsync();
}
