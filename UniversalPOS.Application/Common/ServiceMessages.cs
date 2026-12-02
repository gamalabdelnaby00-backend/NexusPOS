namespace UniversalPOS.Application.Common;

/// <summary>
/// The business-rule messages the services raise are written in Arabic. When the application runs in English the screen
/// asks for the English text of the same message here; a message that is not listed is shown as it is.
/// </summary>
public static class ServiceMessages
{
    private static readonly Dictionary<string, string> English = new(StringComparer.Ordinal)
    {
        // user accounts
        ["لا تملك صلاحية إنشاء الحسابات أو تعديلها."] = "You do not have permission to create or edit accounts.",
        ["اسم المستخدم يجب أن يكون من 3 إلى 50 حرفًا إنجليزيًا أو رقمًا."] = "The username must be 3 to 50 English letters or digits.",
        ["كلمة المرور يجب ألا تقل عن 8 أحرف."] = "The password must be at least 8 characters.",
        ["الموظف غير صالح أو لديه حساب بالفعل."] = "The employee is not valid or already has an account.",
        ["الموظف غير موجود أو غير نشط."] = "The employee does not exist or is inactive.",
        ["اسم المستخدم مستخدم بالفعل."] = "The username is already taken.",
        ["لا يمكنك منح هذا الدور."] = "You cannot grant this role.",
        ["الدور غير موجود أو غير نشط."] = "The role does not exist or is inactive.",
        ["لا يمكنك تغيير دور حسابك الحالي."] = "You cannot change the role of your own account.",
        ["يجب اختيار دور صالح."] = "Choose a valid role.",
        ["الحساب غير موجود."] = "The account does not exist.",
        ["الحساب لا يحتوي على دور حالي."] = "The account has no current role.",
        ["لا يمكنك تغيير دور حساب أعلى منك أو مساويًا لك."] = "You cannot change the role of an account at or above your own level.",
        ["لا يمكنك تعطيل حسابك الحالي."] = "You cannot deactivate your own account.",
        ["لا يمكنك تعديل حساب أعلى منك أو مساويًا لك."] = "You cannot edit an account at or above your own level.",

        // role permissions
        ["معرّف الدور والصلاحية يجب أن يكونا أكبر من صفر."] = "The role and permission ids must be greater than zero.",
        ["الصلاحية غير موجودة أو غير نشطة."] = "The permission does not exist or is inactive.",
        ["لا يمكنك منح صلاحية لا تملكها أو منحها لدور مساوٍ أو أعلى من دورك."] = "You cannot grant a permission you do not have, or grant it to a role at or above your own.",
        ["لا يمكنك تعديل صلاحية لا تملكها."] = "You cannot change a permission you do not have.",
        ["يجب تسجيل الدخول أولاً."] = "You must sign in first.",
        ["لا تملك صلاحية إدارة صلاحيات الأدوار."] = "You do not have permission to manage role permissions.",
        ["لا يمكنك تعديل صلاحيات هذا الدور."] = "You cannot change the permissions of this role.",
        // batches and expiry
        ["لا يمكن إيقاف نظام التشغيلات طالما التشغيلات لسه فيها كمية."] = "Batch stocking cannot be turned off while the batches still hold stock.",
        ["المنتج ده مش بنظام التشغيلات. فعّل التتبع له الأول."] = "This product is not stocked by batch. Turn batch tracking on for it first.",
        ["رقم التشغيلة مطلوب."] = "The batch number is required.",
        ["رقم التشغيلة OPENING محجوز للرصيد الافتتاحي."] = "The batch number OPENING is reserved for the opening stock.",
        ["تاريخ انتهاء الصلاحية مطلوب."] = "The expiry date is required.",
        ["تاريخ الانتهاء فات. ما ينفعش تستلم تشغيلة منتهية."] = "The expiry date has passed. An expired batch cannot be received.",
        ["الكمية لازم تكون أكبر من صفر وحتى 3 منازل عشرية."] = "The quantity must be greater than zero, with at most 3 decimal places.",
        ["التكلفة لا يمكن أن تكون سالبة."] = "The cost cannot be negative.",
        ["التشغيلة دي موجودة بتاريخ انتهاء مختلف."] = "This batch already exists with a different expiry date.",
        ["تاريخ الإنتاج لا يمكن أن يكون بعد تاريخ الانتهاء."] = "The production date cannot be after the expiry date.",
        // shifts and supplier cash
        ["الوردية فيها مبيعات بغير النقدي. اقفلها من شاشة الورديات عشان كل طريقة دفع تتسوّى لوحدها."] = "This shift also has non-cash sales. Close it from the shifts screen so each payment method is settled on its own.",
        ["افتح وردية الأول عشان تسجل دفعة نقدية."] = "Open a shift first to record a cash payment.",
        ["الوردية مقفولة. افتح وردية الأول عشان تسجل دفعة نقدية."] = "The shift is closed. Open a shift first to record a cash payment.",
        ["الوردية دي تخص مستخدم تاني."] = "This shift belongs to another user.",
        ["رقم العملية مطلوب."] = "The operation id is required.",
        ["المبلغ لازم يكون أكبر من صفر وحتى منزلتين عشريتين."] = "The amount must be greater than zero, with at most 2 decimal places.",
        ["تعذر تحديد الفرع الحالي."] = "The current branch could not be determined.",
        ["الطلب ده مش من الطلبات المستلمة للمورد."] = "This order is not one of the supplier's received orders.",
        ["مرتجع المشتريات بيكون على طلب مستلم بس."] = "A purchase return is made on a received order only.",
    };

    /// <summary>ArgumentException appends " (Parameter 'name')" to its message; the screen should not show that.</summary>
    public static string Clean(string? message)
    {
        string text = (message ?? string.Empty).Trim();
        int suffix = text.IndexOf(" (Parameter '", StringComparison.Ordinal);
        return suffix > 0 ? text[..suffix] : text;
    }

    /// <summary>The English text of a known Arabic service message, or null when it is not one of them.</summary>
    public static string? TryGetEnglish(string? arabicMessage) =>
        English.TryGetValue(Clean(arabicMessage), out var text) ? text : null;

    /// <summary>The message in the requested language (unknown messages are returned unchanged, without the parameter suffix).</summary>
    public static string Localize(string message, bool arabic) =>
        arabic ? Clean(message) : TryGetEnglish(message) ?? Clean(message);

    public static IReadOnlyCollection<string> KnownArabicMessages => English.Keys;
}
