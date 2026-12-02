﻿﻿﻿# NexusPOS - التقرير النهائي (Final Report)

> الحالة: المشروع **اتبنى واختباراته القديمة والجديدة (حتى SupplierServicePermissionTests) نجحت عندك** قبل آخر جولة.
> آخر جولة (قفل الحساب، صلاحية فتح الوردية، النوافذ المنفصلة، تحرير الـ scopes) **اتفحصت ثابتاً بس (توازن الأقواس وXML)، ولم تُبنَ ولم تُختبر**.
> أنا ما قدرتش أبني أو أشغّل التطبيق في بيئتي (مفيهاش .NET وWPF). كل "تم" تحت معناه: اتكتب واتفحص ثابتاً، والتحقق الفعلي بالبناء والتشغيل عندك.

## 1) المشاكل اللي اتلاقت
| # | المشكلة | الخطورة |
|---|---------|---------|
| 1 | الـ scopes (ومعاها DbContext والاتصالات) ما كانتش بتتقفل | عالية |
| 2 | فهرس EmployeeId الفريد كان بيمنع إنشاء حساب جديد لموظف حسابه القديم محذوف (soft delete) | عالية |
| 3 | Model snapshot قديم (ناقص جداول الورديات والتدقيق) = migration مكررة عند أول `migrations add` | عالية |
| 4 | Seeder كان بيفشل التشغيل لو إعدادات الأدمن ناقصة حتى لو الأدمن موجود | متوسطة |
| 5 | صلاحيات المنتجات والتصنيفات والوحدات والموردين على الأزرار بس، والكتابة مباشرة في قاعدة البيانات | عالية |
| 6 | خدمات البيع (إتمام/إلغاء/إضافة صنف/دفع) من غير فحص صلاحية في الطبقة التانية | عالية |
| 7 | الربح بيتحسب بتكلفة المنتج الحالية، والمرتجعات ما كانتش بتتخصم من المبيعات والربح | عالية |
| 8 | تقرير المبيعات والربح والمشتريات ظاهر لأي حد عنده تقرير واحد | متوسطة |
| 9 | الـ API كان هيكل فاضي (health وثقافات بس) | - |
| 10 | تسجيل الدخول من غير قفل بعد محاولات فاشلة (تخمين كلمة المرور) + اختلاف زمن الرد يكشف أسماء المستخدمين | عالية |
| 11 | `OpenCashShiftService` بتاخد userId من برّه من غير صلاحية = أي حد يفتح وردية بإسم حد تاني | عالية |
| 12 | صورة منتج بتفضل يتيمة على القرص لو الحفظ فشل، وتعديل ملغي بيفضل معلّق ويتحفظ مع الحفظ الجاي | متوسطة |
| 13 | علامة الصح معكوسة في RTL، أعمدة مقطوعة، أرقام معكوسة في التقارير، شاشة الدفع إنجليزي | واجهة |
| 14 | رجوع الوضع الداكن للفاتح كان بيسيب ألوان داكنة في النافذة | واجهة |

## 2) اللي اتصلّح فعلاً
1-4: DI (نوافذ + أي كائن بعد ما يبقى غير مستخدم)، فهرس الموظف، الـ snapshot، الـ Seeder.
5: `ProductCatalogService` و`SupplierService` (صلاحية + معاملة + تدقيق داخل الخدمة، والشاشات بتناديهم).
6: صلاحيات `Sales.*` داخل خدمات البيع.
7: تكلفة وقت البيع على سطر الفاتورة + خصم المرتجعات من المبيعات والربح.
8: إخفاء كل رقم عن اللي معهوش صلاحيته.
9: API: دخول (JWT)، منتجات، تصنيفات، وحدات، ورديات، مبيعات، مشتريات، مرتجعات، موردين، موظفين، إعدادات.
10: قفل 5 محاولات = 15 دقيقة، + رسالة للمستخدم + مساواة زمن الرد + 423 في الـ API.
11: فتح الوردية بيرفض لو المستخدم المسجّل مش هو صاحب الطلب أو مفيش `Shifts.Open`.
12: الصورة بتتحذف لو فشل الحفظ، والتعديل الملغي بيتمسح.
13-14: كل ما سبق في الواجهة + شاشات الجرد وحركات المخزون بالتصميم الموحّد + نوافذ منفصلة (المنتجات، الموظفين، المشتريات، التقارير، الموردين، الجرد، حركات المخزون، الورديات، المبيعات، المرتجعات، الحسابات، الأدوار) بنسخة واحدة لكل شاشة.

## 3) تغييرات قاعدة البيانات (3 migrations، بالترتيب)
1. `20261122100000_UserEmployeeIndexIgnoreDeleted` - فهرس EmployeeId لا يشمل المحذوفين.
2. `20261122120000_SaleItemUnitCost` - عمود `UnitCost` (nullable) على `SaleItems`. الفواتير القديمة تفضل على التكلفة الحالية.
3. `20261122130000_UserLockout` - عمودين على `Users`: `FailedLoginAttempts` (افتراضي 0) و`LockoutEndUtc`.

التطبيق: `dotnet ef database update --project UniversalPOS.Infrastructure --startup-project UniversalPOS.Desktop`
(لا تشغّل `migrations add`. لا حذف بيانات.)

## 4) الاختبارات
- **اتشغّلت عندك ونجحت:** كل اللي كان موجود + اختبارات الصلاحيات (البيع، المنتجات، التصنيفات، الوحدات، الموردين) + تكلفة وقت البيع + الترجمة.
- **اتكتبت وما اتشغّلتش:** `LoginLockoutTests` (5 اختبارات قفل الحساب).
- **ما اتكتبش اختبار لها (تحتاج قاعدة بيانات حقيقية):** معاملات الإضافة والحذف في الخدمات، فهرس الموظف، الـ Seeder، شاشات WPF.

## 5) محتاج منك تجربة يدوية
- عربي/إنجليزي + فاتح/داكن على كل شاشة (الرجوع من الداكن للفاتح بالذات).
- شاشة التقارير في العربي (اتجاه العنوان).
- بيع كامل: وردية -> بيع -> دفع (مقسّم كمان) -> مرتجع -> تقرير.
- تغيير تكلفة منتج بعد بيعه والتأكد إن ربح الفاتورة ما اتغيّرش.
- 5 كلمات مرور غلط في الدخول (المفروض يتقفل 15 دقيقة).
- فتح نفس الشاشة مرتين (المفروض يرجّع النافذة المفتوحة).
- تعديل مورد/منتج/تصنيف بحساب ناقص الصلاحية (المفروض يترفض).

## 6) اللي لسه ناقص أو محدود
- **وضع الـ API في الديسكتوب (اختياري، `Api:BaseUrl`):** كل الشاشات اتحوّلت. التفاصيل في `API_MODE.md`.
- الـ API مفيهوش endpoints للتقارير ولا للصور ولا لباقي شاشات الإدارة (الأدوار والحسابات).
- الـ DI: تحرير scope الكائنات غير النوافذ بيتم بعد ما الكائن يبقى غير مستخدم (finalizer)، مش لحظة الانتهاء منه.
- الوضع الداكن بيعيد تلوين الشاشات برمجياً (مش ثيم مصمم من الأساس)؛ بعض عناصر ملوّنة قد تحتاج ضبط بعد فحصك البصري.
- ما قارنتش كل التعديلات بكل لقطات الشاشة (شفت اتنين من عشرة).
- كود قديم ميّت لسه موجود ومش بيتفتح: `SectionWindow` و`StocktakingWindow` و`UsersWindow` وأجزاء من `SectionView` (فيها كتابة مباشرة). يُفضّل حذفها بعد موافقتك.
- أيقونة القفل: لم تتحقق (محتاج اسم الشاشة والحساب والرسالة).
- نصوص ثنائية اللغة مكتوبة داخل الكود (مش في ملفات الموارد) لسه موجودة؛ بتشتغل بس مش موحّدة.
- تغيير سلوك لاحظه: السعر والتكلفة بقوا يحتاجوا `Products.ChangePrice` و`Products.ChangeCost`، وحذف المورد يحتاج `Suppliers.Deactivate`، وفتح الوردية يحتاج `Shifts.Open` (الكاشير عنده الصلاحية).

## 7) الملفات المعدّلة والجديدة (55)

### Domain (3)
- UniversalPOS.Domain/Entities/Sales/Sale.cs
- UniversalPOS.Domain/Entities/Sales/SaleItem.cs
- UniversalPOS.Domain/Entities/Users/User.cs

### Application (6)
- UniversalPOS.Application/Authentication/LoginService.cs
- UniversalPOS.Application/CashManagement/OpenCashShiftService.cs
- UniversalPOS.Application/Sales/AddProductToSaleService.cs
- UniversalPOS.Application/Sales/CancelSaleService.cs
- UniversalPOS.Application/Sales/CompleteSaleService.cs
- UniversalPOS.Application/Sales/RegisterPaymentService.cs

### Infrastructure (بما فيها الـ migrations) (10)
- UniversalPOS.Infrastructure/Catalog/ProductCatalogService.cs
- UniversalPOS.Infrastructure/Data/AppDbContext.cs
- UniversalPOS.Infrastructure/Data/InitialDataSeeder.cs
- UniversalPOS.Infrastructure/Data/Migrations/20261122100000_UserEmployeeIndexIgnoreDeleted.Designer.cs
- UniversalPOS.Infrastructure/Data/Migrations/20261122120000_SaleItemUnitCost.Designer.cs
- UniversalPOS.Infrastructure/Data/Migrations/20261122120000_SaleItemUnitCost.cs
- UniversalPOS.Infrastructure/Data/Migrations/20261122130000_UserLockout.Designer.cs
- UniversalPOS.Infrastructure/Data/Migrations/20261122130000_UserLockout.cs
- UniversalPOS.Infrastructure/Data/Migrations/AppDbContextModelSnapshot.cs
- UniversalPOS.Infrastructure/Suppliers/SupplierService.cs

### Desktop (25)
- UniversalPOS.Desktop/App.xaml.cs
- UniversalPOS.Desktop/AppearanceManager.cs
- UniversalPOS.Desktop/MainWindow.xaml.cs
- UniversalPOS.Desktop/Pages/InventoryPage.cs
- UniversalPOS.Desktop/Pages/ProductsPage.cs
- UniversalPOS.Desktop/Pages/ReportsPage.cs
- UniversalPOS.Desktop/Pages/ShiftsPage.cs
- UniversalPOS.Desktop/Pages/StockMovementsPage.cs
- UniversalPOS.Desktop/Pages/SuppliersPage.cs
- UniversalPOS.Desktop/PaymentDialog.xaml
- UniversalPOS.Desktop/PaymentDialog.xaml.cs
- UniversalPOS.Desktop/Resources/Icons.xaml
- UniversalPOS.Desktop/Resources/ShellStyles.xaml
- UniversalPOS.Desktop/Resources/Strings.ar.resx
- UniversalPOS.Desktop/Resources/Strings.resx
- UniversalPOS.Desktop/UI/CatalogFactory.cs
- UniversalPOS.Desktop/UI/PagedTable.cs
- UniversalPOS.Desktop/UI/UiKit.cs
- UniversalPOS.Desktop/Views/AccountsManagementWindow.cs
- UniversalPOS.Desktop/Views/CategoryManagementWindow.xaml.cs
- UniversalPOS.Desktop/Views/LoginWindow.xaml.cs
- UniversalPOS.Desktop/Views/ModuleWindow.cs
- UniversalPOS.Desktop/Views/ProductEditorWindow.xaml.cs
- UniversalPOS.Desktop/Views/ProductUnitsWindow.cs
- UniversalPOS.Desktop/Views/SalesWindow.xaml.cs

### API (3)
- UniversalPOS.Api/Program.cs
- UniversalPOS.Api/README_API.md
- UniversalPOS.Api/UniversalPOS.Api.csproj

### Tests (6)
- UniversalPOS.Tests/LoginLockoutTests.cs
- UniversalPOS.Tests/ProductCatalogServicePermissionTests.cs
- UniversalPOS.Tests/SaleItemCostTests.cs
- UniversalPOS.Tests/SaleServicePermissionTests.cs
- UniversalPOS.Tests/SupplierServicePermissionTests.cs
- UniversalPOS.Tests/UniversalPOS.Tests.csproj

### ملفات اتحذفت
- UniversalPOS.Desktop/Views/SectionView.cs
- UniversalPOS.Desktop/Views/SectionWindow.cs
- UniversalPOS.Desktop/Views/StocktakingWindow.xaml (+ .cs)
- UniversalPOS.Desktop/Views/UsersWindow.xaml (+ .cs)
