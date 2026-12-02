using System.Reflection;
using System.Collections.Generic;
using System.Threading.Tasks;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Domain.Entities;
using Xunit;

namespace UniversalPOS.Tests;

public sealed class ReturnTestRepository : ISaleReturnRepository
{
    private int _nextId = 1;

    private readonly Dictionary<int, CashShift> _shifts = new();

    public List<SaleReturn> Returns { get; } = new();

    public List<SaleReturnPayment> Payments { get; } = new();

    public List<CashMovement> CashMovements { get; } = new();

    public decimal PreviouslyReturnedQuantity { get; set; }

    public decimal PreviouslyRefundedAmount { get; set; }

    public void SetCashShift(int id, CashShift shift)
        => _shifts[id] = shift;

    public Task<decimal> GetPreviouslyReturnedQuantityAsync(int saleItemId)
        => Task.FromResult(PreviouslyReturnedQuantity);

    public Task<decimal> GetPreviouslyRefundedAmountAsync(int saleId)
        => Task.FromResult(PreviouslyRefundedAmount);

    public Task<CashShift?> GetCashShiftAsync(int cashShiftId)
    {
        _shifts.TryGetValue(cashShiftId, out var shift);
        return Task.FromResult(shift);
    }

    public Task AddAsync(SaleReturn saleReturn)
    {
        SetPrivateId(saleReturn, _nextId++);
        Returns.Add(saleReturn);

        return Task.CompletedTask;
    }

    public Task AddPaymentAsync(SaleReturnPayment payment)
    {
        Payments.Add(payment);

        return Task.CompletedTask;
    }

    public Task AddCashMovementAsync(CashMovement movement)
    {
        CashMovements.Add(movement);

        return Task.CompletedTask;
    }

    public Task SaveChangesAsync()
        => Task.CompletedTask;

    private static void SetPrivateId(SaleReturn saleReturn, int id)
    {
        var property = typeof(SaleReturn).GetProperty(
            nameof(SaleReturn.Id),
            BindingFlags.Instance |
            BindingFlags.Public |
            BindingFlags.NonPublic);

        Assert.NotNull(property);
        property!.SetValue(saleReturn, id);
    }
}
