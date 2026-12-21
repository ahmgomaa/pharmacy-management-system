using System.ComponentModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Localization;

public sealed class Loc : ObservableObject
{
    public static Loc Instance { get; } = new();

    private static readonly Dictionary<string, (string Ar, string En)> Strings = new()
    {
        ["app.title"] = ("نظام إدارة الصيدلية", "Pharmacy Management System"),
        ["app.version"] = ("إصدار", "Version"),
        ["login.title"] = ("تسجيل الدخول", "Sign in"),
        ["login.subtitle"] = ("أدخل بيانات حسابك للدخول إلى الصيدلية", "Enter your account details to open the pharmacy"),
        ["login.username"] = ("اسم المستخدم", "Username"),
        ["login.password"] = ("كلمة المرور", "Password"),
        ["login.signin"] = ("دخول", "Sign in"),
        ["login.signingin"] = ("جارٍ الدخول…", "Signing in…"),
        ["login.failed"] = ("تعذر تسجيل الدخول.", "Sign-in failed."),
        ["login.server"] = ("الخادم", "Server"),
        ["login.offline"] = ("تعذر الوصول إلى الخادم.", "The server could not be reached."),
        ["header.branch"] = ("الفرع", "Branch"),
        ["header.register"] = ("كاشير", "Register"),
        ["header.user"] = ("المستخدم", "User"),
        ["header.shift"] = ("الوردية", "Shift"),
        ["header.date"] = ("تاريخ العمل", "Working date"),
        ["header.online"] = ("متصل", "Online"),
        ["header.offline"] = ("غير متصل", "Offline"),
        ["menu.sales"] = ("مبيعات", "Sales"),
        ["menu.purchases"] = ("مشتريات", "Purchases"),
        ["menu.inventory"] = ("المخزون", "Inventory"),
        ["menu.shortages"] = ("النواقص", "Shortages"),
        ["menu.customers"] = ("العملاء", "Customers"),
        ["menu.suppliers"] = ("الموردون", "Suppliers"),
        ["menu.finance"] = ("المالية", "Finance"),
        ["menu.reports"] = ("التقارير", "Reports"),
        ["menu.settings"] = ("الإعدادات", "Settings"),
        ["screen.medicines"] = ("الأصناف", "Medicines"),
        ["screen.placeholder"] = ("هذه الشاشة قيد التنفيذ", "This screen is not built yet"),
        ["status.ready"] = ("جاهز", "Ready"),
        ["status.alerts.none"] = ("لا تنبيهات", "No alerts"),
        ["status.language"] = ("اللغة", "Language"),
        ["status.lang.value"] = ("العربية", "English"),
        ["medicines.search"] = ("بحث بالاسم أو الكود أو المادة الفعالة", "Search by name, code or generic"),
        ["medicines.searchAction"] = ("بحث", "Search"),
        ["medicines.refresh"] = ("تحديث", "Refresh"),
        ["medicines.loading"] = ("جارٍ تحميل الأصناف…", "Loading medicines…"),
        ["medicines.empty"] = ("لا توجد أصناف مطابقة.", "No medicines match this search."),
        ["medicines.failed"] = ("تعذر تحميل الأصناف.", "The medicines could not be loaded."),
        ["medicines.page"] = ("صفحة", "Page"),
        ["medicines.of"] = ("من", "of"),
        ["medicines.items"] = ("صنف", "items"),
        ["medicines.prev"] = ("السابق", "Previous"),
        ["medicines.next"] = ("التالي", "Next"),
        ["medicines.readonly"] = ("عرض فقط", "Read only"),
        ["column.number"] = ("#", "#"),
        ["column.sku"] = ("الكود", "Code"),
        ["column.nameAr"] = ("الاسم العربي", "Arabic name"),
        ["column.nameEn"] = ("الاسم الإنجليزي", "English name"),
        ["column.generic"] = ("المادة الفعالة", "Generic"),
        ["column.form"] = ("الشكل الدوائي", "Form"),
        ["column.route"] = ("طريقة الاستخدام", "Route"),
        ["column.units"] = ("العبوة", "Pack"),
        ["column.price"] = ("سعر البيع", "Selling price"),
        ["column.prescription"] = ("وصفة", "Rx"),
        ["column.controlled"] = ("مراقب", "Controlled"),
        ["yes"] = ("نعم", "Yes"),
        ["no"] = ("لا", "No")
    };

    private bool _isArabic = true;

    public bool IsArabic => _isArabic;

    public string this[string key] => Strings.TryGetValue(key, out var value)
        ? (_isArabic ? value.Ar : value.En)
        : key;

    public CultureInfo Culture => _isArabic ? new CultureInfo("ar-EG") : new CultureInfo("en-US");

    public bool IsRightToLeft => _isArabic;

    public void SetLanguage(bool arabic)
    {
        if (_isArabic == arabic)
        {
            return;
        }

        _isArabic = arabic;
        OnPropertyChanged(nameof(IsArabic));
        OnPropertyChanged(nameof(IsRightToLeft));
        OnPropertyChanged(nameof(Culture));
        OnPropertyChanged("Item[]");
    }

    public void Toggle() => SetLanguage(!_isArabic);

    public string FormatDate(DateTime value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public string FormatMoney(decimal value) => "EGP " + value.ToString("0.00", CultureInfo.InvariantCulture);
}
