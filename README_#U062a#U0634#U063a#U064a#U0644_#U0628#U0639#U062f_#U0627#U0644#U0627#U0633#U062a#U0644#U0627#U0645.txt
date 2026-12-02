NexusPOS - خطوات بعد استلام المشروع
====================================

1) فك الضغط واستبدل مجلد المشروع بالكامل (أو انسخه فوقه). هذا هو المشروع الكامل بكل التعديلات، فلا حاجة لأي ملف zip جزئي سابق.
   لو كان عندك ملفات قديمة غير مستخدمة (مثل StocktakingWindow / UserAccountsWindow / OpenShiftWindow) فهي ما زالت موجودة ولا تضر.

2) افتح الحل NexusPOS.slnx ثم Build. أي خطأ في الـ Build ابعته.

3) Migration واحدة تجمع كل تغييرات قاعدة البيانات (الجرد، الورديات، المرتجعات، الحسابات):

   Add-Migration NexusPosStage2 -Project UniversalPOS.Infrastructure -StartupProject UniversalPOS.Desktop -OutputDir Data/Migrations
   Update-Database -Project UniversalPOS.Infrastructure -StartupProject UniversalPOS.Desktop

   (أو من الـ CLI)
   dotnet ef migrations add NexusPosStage2 --project UniversalPOS.Infrastructure --startup-project UniversalPOS.Desktop --output-dir Data/Migrations
   dotnet ef database update --project UniversalPOS.Infrastructure --startup-project UniversalPOS.Desktop

4) اختياري: شغّل NexusPOS_ArabicDigitsToEnglish.sql (موجود مع الملفات المسلّمة) لتحويل الأرقام العربية المخزنة قديمًا.

5) صلاحيات الكاشير: دور Cashier الافتراضي لا يملك المشتريات ولا الجرد ولا حركات المخزون. امنحها له من شاشة الأدوار والصلاحيات لتظهر في قائمته.

6) التحديث الأخير (الأولويات): يلزم Migration إضافية لعمود ApprovedByUserId في SaleReturns:
   Add-Migration ReturnsApproval -Project UniversalPOS.Infrastructure -StartupProject UniversalPOS.Desktop -OutputDir Data/Migrations
   Update-Database -Project UniversalPOS.Infrastructure -StartupProject UniversalPOS.Desktop
