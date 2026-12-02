using System;
using UniversalPOS.Application.Authentication;

namespace UniversalPOS.Desktop.UI;

/// <summary>Messages of the account screens, in the language of the interface.</summary>
internal static class AccountText
{
    public static string Error(Exception ex)
    {
        if (ex is AccountException account)
        {
            return account.Code switch
            {
                AccountException.UserNameInvalid => AppLanguage.R("AccountText_TheUsernameIs3To"),
                AccountException.UserNameTaken => AppLanguage.R("AccountText_TheUsernameIsAlreadyTaken"),
                AccountException.WeakPassword => AppLanguage.R("AccountText_ThePasswordMustBeAt"),
                AccountException.PasswordMismatch => AppLanguage.R("AccountText_ThePasswordAndItsConfirmation"),
                AccountException.EmployeeNotFound => AppLanguage.R("AccountText_NoActiveEmployeeHasThis"),
                AccountException.EmployeeInactive => AppLanguage.R("AccountText_ThisEmployeeIsNotActive"),
                AccountException.EmployeeHasAccount => AppLanguage.R("AccountText_ThisEmployeeAlreadyHasAn"),
                AccountException.RoleRequired => AppLanguage.R("AccountText_ChooseARole"),
                AccountException.RoleNotAllowed => AppLanguage.R("AccountText_YouCannotGrantThisRole"),
                AccountException.RoleNotFound => AppLanguage.R("AccountText_TheRoleDoesNotExist"),
                AccountException.AccountNotFound => AppLanguage.R("AccountText_TheAccountDoesNotExist"),
                AccountException.CannotChangeOwnAccess => AppLanguage.R("AccountText_YouCannotChangeTheRole"),
                AccountException.CannotDeleteSelf => AppLanguage.R("AccountText_YouCannotDeleteYourOwn"),
                AccountException.PermissionNotFound => AppLanguage.R("AccountText_ThePermissionDoesNotExist"),
                AccountException.OverrideReasonRequired => AppLanguage.R("AccountText_EnterAReasonUpTo"),
                AccountException.CannotGrantPermission => AppLanguage.T($"لا يمكنك منح صلاحية لا تملكها ({account.Message}).", $"You cannot grant a permission you do not hold ({account.Message})."),
                AccountException.HigherAccount => AppLanguage.R("AccountText_YouCannotChangeAnAccount"),
                _ => account.Message
            };
        }

        if (ex is UnauthorizedAccessException && ex.Message.Any(c => c >= '\u0600' && c <= '\u06FF'))
            return UniversalPOS.Application.Common.ServiceMessages.Localize(ex.Message, AppLanguage.IsArabic);

        return ErrorMessageMapper.ToUserMessage(ex);
    }
}
