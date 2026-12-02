using System;
using System.Threading.Tasks;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;

using UniversalPOS.Application.Security;

namespace UniversalPOS.Application.Sales;

public class RegisterPaymentService
{
    private readonly ISaleRepository _saleRepository;
    private readonly PermissionChecker? _permissions;
    private readonly IUnitOfWork? _unitOfWork;
    private readonly CurrentUserSession? _session;
    private readonly ICashShiftRepository? _shiftRepository;

    public RegisterPaymentService(ISaleRepository saleRepository, PermissionChecker? permissions = null,
        IUnitOfWork? unitOfWork = null, CurrentUserSession? session = null, ICashShiftRepository? shiftRepository = null)
    {
        _saleRepository = saleRepository;
        _permissions = permissions;
        _unitOfWork = unitOfWork;
        _session = session;
        _shiftRepository = shiftRepository;
    }

    public async Task ExecuteAsync(int saleId,decimal amount,PaymentMethod method,string? walletProvider = null)
    {
        _permissions?.DemandPermission(PermissionCodes.Sales.RegisterPayment);

        // The sale is read and the payment saved in one transaction: two payments arriving together (a double click, two
        // terminals) are handled one after the other, and the second one is checked against what the first one paid.
        await SaleGuard.RunAsync(_unitOfWork, async () =>
        {
            var sale = await _saleRepository.GetByIdAsync(saleId);

            if (sale is null)
                throw new InvalidOperationException("Sale not found.");

            SaleGuard.EnsureOwner(sale, _session);
            await SaleGuard.EnsureShiftOpenAsync(sale, _shiftRepository);

            var payment = new Payment(amount, method, walletProvider);

            sale.AddPayment(payment);

            await _saleRepository.UpdateAsync(sale);
        });
    }

    public async Task ExecuteSplitPaymentAsync(int saleId,decimal firstAmount,PaymentMethod firstMethod,
        decimal secondAmount,PaymentMethod secondMethod,string? firstWalletProvider = null,string? secondWalletProvider = null)
    {
        _permissions?.DemandPermission(PermissionCodes.Sales.RegisterSplitPayment);

        if (firstMethod == secondMethod)
            throw new InvalidOperationException("Payment methods must be different.");

        await SaleGuard.RunAsync(_unitOfWork, async () =>
        {
            var sale = await _saleRepository.GetByIdAsync(saleId);

            if (sale is null)
                throw new InvalidOperationException("Sale not found.");

            SaleGuard.EnsureOwner(sale, _session);
            await SaleGuard.EnsureShiftOpenAsync(sale, _shiftRepository);

            var firstPayment = new Payment(firstAmount, firstMethod, firstWalletProvider);

            var secondPayment = new Payment(secondAmount, secondMethod, secondWalletProvider);

            sale.AddPayment(firstPayment);
            sale.AddPayment(secondPayment);

            // Inside the unit of work both payments are saved together by its single save; the repository's own
            // transaction is only for callers that have none (it cannot be opened inside another one).
            if (_unitOfWork is null)
                await _saleRepository.RegisterSplitPaymentAsync(sale);
            else
                await _saleRepository.UpdateAsync(sale);
        });
    }
}
