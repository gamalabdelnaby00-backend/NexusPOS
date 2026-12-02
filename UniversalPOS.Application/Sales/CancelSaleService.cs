using System;
using System.Collections.Generic;
using System.Text;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Repositories;
using UniversalPOS.Application.Authentication;

using UniversalPOS.Application.Security;

namespace UniversalPOS.Application.Sales;

public class CancelSaleService
{
    private readonly ISaleRepository _saleRepository;
    private readonly PermissionChecker? _permissions;
    private readonly IUnitOfWork? _unitOfWork;
    private readonly CurrentUserSession? _session;

    public CancelSaleService(ISaleRepository saleRepository, PermissionChecker? permissions = null,
        IUnitOfWork? unitOfWork = null, CurrentUserSession? session = null)
    {
        _saleRepository = saleRepository;
        _permissions = permissions;
        _unitOfWork = unitOfWork;
        _session = session;
    }

    public async Task ExecuteAsync(int saleId)
    {
        _permissions?.DemandPermission(PermissionCodes.Sales.Cancel);

        await SaleGuard.RunAsync(_unitOfWork, async () =>
        {
            var sale = await _saleRepository.GetByIdAsync(saleId);

            if (sale is null)
                throw new InvalidOperationException("Sale not found.");

            // Only the seller cancels their own draft; it can still be cleaned up after the shift has been closed.
            SaleGuard.EnsureOwner(sale, _session, requireActiveShift: false);

            sale.Cancel();

            await _saleRepository.UpdateAsync(sale);
        });
    }
}
