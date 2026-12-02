using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Batches;
using UniversalPOS.Infrastructure.Data;

namespace UniversalPOS.Infrastructure.Repositories;

public sealed class ExpiryReportRepository : IExpiryReportRepository
{
    private const int MaxRows = 5000;

    private readonly AppDbContext _db;

    public ExpiryReportRepository(AppDbContext db) => _db = db;

    public async Task<IReadOnlyList<ExpiryStockRow>> ListAsync(ExpiryQuery q)
    {
        // BatchStocks are scoped to the current branch by the context; the cross-branch report lifts that on purpose.
        var stocks = q.AllBranches ? _db.BatchStocks.IgnoreQueryFilters() : _db.BatchStocks;

        var query = from s in stocks.AsNoTracking()
                    join b in _db.ProductBatches.AsNoTracking() on s.BatchId equals b.Id
                    join p in _db.Products.AsNoTracking() on b.ProductId equals p.Id
                    join br in _db.Branches.AsNoTracking() on s.BranchId equals br.Id
                    where s.Quantity > 0m
                    select new { s, b, p, br };

        if (!string.IsNullOrWhiteSpace(q.ProductTerm))
        {
            string term = q.ProductTerm.Trim();
            query = query.Where(x => x.p.Name.Contains(term) || x.p.Code.Contains(term) || x.p.Barcode.Contains(term));
        }

        if (!string.IsNullOrWhiteSpace(q.BatchNumber))
        {
            string number = q.BatchNumber.Trim();
            query = query.Where(x => x.b.BatchNumber.Contains(number));
        }

        if (q.ExpiresFrom is DateTime from)
        {
            DateTime day = from.Date;
            query = query.Where(x => x.b.ExpiryDate != null && x.b.ExpiryDate >= day);
        }

        if (q.ExpiresTo is DateTime to)
        {
            DateTime day = to.Date;
            query = query.Where(x => x.b.ExpiryDate != null && x.b.ExpiryDate <= day);
        }

        return await query
            .OrderBy(x => x.b.ExpiryDate == null).ThenBy(x => x.b.ExpiryDate).ThenBy(x => x.p.Name)
            .Take(MaxRows)
            .Select(x => new ExpiryStockRow(x.br.Id, x.br.Name, x.p.Id, x.p.Code, x.p.Name, x.b.Id, x.b.BatchNumber,
                x.b.ProductionDate, x.b.ExpiryDate, x.s.Quantity, x.b.UnitCost))
            .ToListAsync();
    }
}
