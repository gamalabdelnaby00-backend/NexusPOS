using System;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.SalesReturns;

namespace UniversalPOS.Desktop.UI;

/// <summary>Messages of the return screen, in the language of the interface.</summary>
internal static class ReturnText
{
    public static string Error(Exception ex)
    {
        if (ex is ReturnException r)
        {
            string detail = r.Detail is { Length: > 0 } d ? d : string.Empty;
            return r.Code switch
            {
                ReturnException.NoOpenShift => AppLanguage.R("ReturnText_ThereIsNoOpenShift"),
                ReturnException.ShiftNotOpen => AppLanguage.R("ReturnText_YourCurrentShiftIsNot"),
                ReturnException.SaleNotFound => AppLanguage.R("ReturnText_TheInvoiceNumberDoesNot"),
                ReturnException.SaleNotCompleted => AppLanguage.R("ReturnText_ThisInvoiceIsNotCompleted"),
                ReturnException.WindowExpired => AppLanguage.T($"انتهت مدة الإرجاع: مرّ أكثر من 48 ساعة على إصدار الفاتورة ({detail} ساعة). لم يتم إنشاء أي مرتجع.",
                    $"The return period has ended: more than 48 hours have passed since the invoice ({detail} hours). No return was created."),
                ReturnException.CrossBranch => AppLanguage.R("ReturnText_ThisInvoiceBelongsToAnother"),
                ReturnException.QuantityExceeded => AppLanguage.T($"الكمية أكبر من المتاح للإرجاع ({detail}).", $"The quantity is more than what can still be returned ({detail})."),
                ReturnException.InvalidQuantity => AppLanguage.R("ReturnText_InvalidQuantityAboveZeroWith"),
                ReturnException.NothingSelected => AppLanguage.R("ReturnText_SelectAtLeastOneProduct"),
                ReturnException.ReasonRequired => AppLanguage.R("ReturnText_TheReturnReasonIsRequired"),
                ReturnException.DrawerTooLow => AppLanguage.T($"النقدية في الدرج ({detail}) لا تكفي لرد هذا المبلغ نقدًا. أضف إيداعًا للدرج أو اطلب من المشرف.", $"The cash in the drawer ({detail}) is not enough to refund this amount. Add a deposit to the drawer or ask a supervisor."),
                ReturnException.RefundExceedsPaid => AppLanguage.R("ReturnText_RefundsCannotExceedWhatWas"),
                ReturnException.SupervisorInvalid => AppLanguage.R("ReturnText_TheSupervisorSLoginIs"),
                ReturnException.MethodNeedsApproval => AppLanguage.R("ReturnText_RefundingWithAMethodOther"),
                _ => r.Message
            };
        }

        if (ex is ConcurrencyConflictException)
            return AppLanguage.R("ReturnText_AnotherOperationChangedThisData");

        return ErrorMessageMapper.ToUserMessage(ex);
    }
}
