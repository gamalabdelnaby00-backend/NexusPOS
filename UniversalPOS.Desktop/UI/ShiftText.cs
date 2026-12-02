using System;
using UniversalPOS.Application.CashManagement;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Domain.Enums;

namespace UniversalPOS.Desktop.UI;

/// <summary>Names and messages of the shift screens, in the language of the interface.</summary>
internal static class ShiftText
{
    public static string MethodName(PaymentMethod method) => method switch
    {
        PaymentMethod.Cash => AppLanguage.R("ShiftText_Cash"),
        PaymentMethod.Card => AppLanguage.R("ShiftText_Card"),
        PaymentMethod.EWallet => AppLanguage.R("ShiftText_EWallet"),
        PaymentMethod.InstaPay => "InstaPay",
        PaymentMethod.BankTransfer => AppLanguage.R("ShiftText_BankTransfer"),
        _ => method.ToString()
    };

    public static string Outcome(ShiftOutcome outcome) => outcome switch
    {
        ShiftOutcome.Open => AppLanguage.R("Shifts_Open"),
        ShiftOutcome.Balanced => AppLanguage.R("ShiftText_Balanced"),
        ShiftOutcome.Shortage => AppLanguage.R("ShiftText_Shortage"),
        ShiftOutcome.Surplus => AppLanguage.R("ShiftText_Surplus"),
        _ => AppLanguage.R("ShiftText_Differences")
    };

    public static string OutcomeKind(ShiftOutcome outcome) => outcome switch
    {
        ShiftOutcome.Open => "blue",
        ShiftOutcome.Balanced => "green",
        ShiftOutcome.Shortage => "red",
        _ => "orange"
    };

    public static string Error(Exception ex)
    {
        if (ex is ShiftException shift)
        {
            return shift.Code switch
            {
                ShiftException.EmployeeNotFound => AppLanguage.R("ShiftText_NoEmployeeHasThisCode"),
                ShiftException.EmployeeInactive => AppLanguage.R("AccountText_ThisEmployeeIsNotActive"),
                ShiftException.EmployeeNotYours => AppLanguage.R("ShiftText_ThisCodeDoesNotBelong"),
                ShiftException.AccountNotLinked => AppLanguage.R("ShiftText_YourAccountIsNotLinked"),
                ShiftException.AlreadyOpen => AppLanguage.R("ShiftText_YouAlreadyHaveAnOpen"),
                ShiftException.NoTerminal => AppLanguage.R("ShiftText_NoPOSTerminalIsFree"),
                ShiftException.InvalidAmount => AppLanguage.R("ShiftText_InvalidAmountCashCannotBe"),
                ShiftException.NotOpen => AppLanguage.R("ShiftText_ThisShiftIsNoLonger"),
                ShiftException.NegativeExpected => AppLanguage.R("ShiftText_ExpectedCashIsNegativeReview"),
                ShiftException.ShiftNotFound => AppLanguage.R("ShiftText_TheShiftWasNotFound"),
                _ => shift.Message
            };
        }

        if (ex is ConcurrencyConflictException)
            return AppLanguage.R("ShiftText_TheShiftWasChangedBy");

        return ErrorMessageMapper.ToUserMessage(ex);
    }
}
