using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Domain.Entities.Settings;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Infrastructure.Repositories;

public sealed class ReceiptTemplateRepository : IReceiptTemplateRepository
{
    private readonly AppDbContext _dbContext;

    public ReceiptTemplateRepository(AppDbContext dbContext) => _dbContext = dbContext;

    public async Task<ReceiptTemplate> GetAsync()
    {
        var template = await _dbContext.ReceiptTemplates.OrderBy(t => t.Id).FirstOrDefaultAsync();
        if (template is not null)
            return template;

        template = ReceiptTemplate.CreateDefault();
        await _dbContext.ReceiptTemplates.AddAsync(template);
        await _dbContext.SaveChangesAsync();
        return template;
    }

    public async Task SaveChangesAsync() => await _dbContext.SaveChangesAsync();
}
