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
        ["menu.returns"] = ("المرتجعات", "Returns"),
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
        ["no"] = ("لا", "No"),
        ["menu.receiving"] = ("استلام بضاعة", "Goods receiving"),
        ["receiving.invoice"] = ("رقم فاتورة المورد", "Supplier invoice"),
        ["receiving.search"] = ("ابحث عن صنف لإضافته (F2)", "Search a product to add (F2)"),
        ["receiving.lines"] = ("أصناف الاستلام", "Receipt lines"),
        ["receiving.batch"] = ("التشغيلة", "Batch"),
        ["receiving.expiry"] = ("الانتهاء", "Expiry"),
        ["receiving.qty"] = ("الكمية", "Qty"),
        ["receiving.cost"] = ("سعر التكلفة", "Unit cost"),
        ["receiving.lineCost"] = ("إجمالي السطر", "Line cost"),
        ["receiving.total"] = ("إجمالي التكلفة", "Total cost"),
        ["receiving.post"] = ("تسجيل الاستلام (F9)", "Post receipt (F9)"),
        ["receiving.saved"] = ("تم تسجيل الاستلام:", "Receipt posted:"),
        ["receiving.failed"] = ("تعذر تسجيل الاستلام.", "The receipt could not be posted."),
        ["receiving.batchRequired"] = ("كل سطر يحتاج رقم تشغيلة.", "Every line needs a batch number."),
        ["receiving.quantityRequired"] = ("كل سطر يحتاج كمية أكبر من صفر.", "Every line needs a quantity above zero."),
        ["receiving.remove"] = ("حذف السطر", "Remove line"),
        ["receiving.clear"] = ("إلغاء", "Clear"),
        ["receiving.hint"] = ("F2 بحث · F9 تسجيل الاستلام · Esc حذف سطر", "F2 search · F9 post receipt · Esc remove line"),
        ["menu.shift"] = ("الوردية", "Shift"),
        ["shift.open"] = ("فتح وردية", "Open shift"),
        ["shift.opening"] = ("النقدية الافتتاحية", "Opening float"),
        ["shift.close"] = ("إغلاق الوردية", "Close shift"),
        ["shift.closing"] = ("النقدية المعدودة", "Counted cash"),
        ["shift.current"] = ("الوردية الحالية", "Current shift"),
        ["shift.none"] = ("لا توجد وردية", "No shift"),
        ["shift.opened"] = ("تم فتح الوردية.", "The shift is open."),
        ["shift.openedAt"] = ("بدأت", "Opened"),
        ["shift.closed"] = ("تم إغلاق الوردية.", "The shift is closed."),
        ["shift.notClosed"] = ("—", "—"),
        ["shift.movements"] = ("حركات النقدية", "Cash movements"),
        ["shift.movementAmount"] = ("المبلغ", "Amount"),
        ["shift.movementKind"] = ("النوع", "Kind"),
        ["shift.kind.in"] = ("إيداع", "Pay in"),
        ["shift.kind.out"] = ("سحب", "Pay out"),
        ["shift.kind.expense"] = ("مصروف", "Expense"),
        ["shift.reason"] = ("البيان", "Note"),
        ["shift.add"] = ("تسجيل الحركة", "Record movement"),
        ["shift.movementsTotal"] = ("صافي الحركات", "Net movements"),
        ["shift.expected"] = ("النقدية المتوقعة", "Expected cash"),
        ["shift.actual"] = ("النقدية المعدودة", "Counted cash"),
        ["shift.variance"] = ("الفرق", "Variance"),
        ["shift.negative"] = ("المبلغ لا يمكن أن يكون سالباً.", "The amount cannot be negative."),
        ["shift.amountPositive"] = ("المبلغ يجب أن يكون أكبر من صفر.", "The amount must be greater than zero."),
        ["shift.movementSaved"] = ("تم تسجيل الحركة.", "Movement recorded."),
        ["shift.failed"] = ("تعذر تنفيذ العملية.", "The operation could not be completed."),
        ["shift.hint"] = ("F5 تحديث · F9 إغلاق الوردية", "F5 refresh · F9 close shift"),
        ["column.movement"] = ("الحركة", "Movement"),
        ["column.amount"] = ("المبلغ", "Amount"),
        ["column.note"] = ("البيان", "Note"),
        ["column.time"] = ("الوقت", "Time"),
        ["return.receipt"] = ("رقم الفاتورة", "Receipt number"),
        ["return.find"] = ("بحث عن الفاتورة (F2)", "Find receipt (F2)"),
        ["return.lines"] = ("أصناف الفاتورة", "Receipt lines"),
        ["return.noSale"] = ("ابحث برقم الفاتورة لعرض الأصناف.", "Search by receipt number to load the lines."),
        ["return.reason"] = ("سبب الإرجاع", "Reason"),
        ["return.refund"] = ("قيمة الإرجاع", "Refund"),
        ["return.post"] = ("تسجيل الإرجاع (F9)", "Post return (F9)"),
        ["return.posted"] = ("تم تسجيل الإرجاع بقيمة", "Return posted for"),
        ["return.restock"] = ("إعادة للمخزن", "Restock"),
        ["return.all"] = ("الكل للمخزن", "All restock"),
        ["return.none"] = ("لا شيء للمخزن", "None restock"),
        ["return.clear"] = ("إلغاء", "Clear"),
        ["return.notFound"] = ("لا توجد فاتورة بهذا الرقم.", "No receipt matches that number."),
        ["return.failed"] = ("تعذر تسجيل الإرجاع.", "The return could not be posted."),
        ["return.hint"] = ("F2 بحث عن الفاتورة · F9 تسجيل الإرجاع · Esc إلغاء", "F2 find receipt · F9 post return · Esc clear"),
        ["column.sold"] = ("المباع", "Sold"),
        ["column.returnQty"] = ("الكمية المرتجعة", "Return qty"),

        ["sale.search"] = ("ابحث بالاسم أو الكود (F2)", "Search by name or code (F2)"),
        ["sale.searchAction"] = ("بحث", "Search"),
        ["sale.results"] = ("نتائج البحث", "Search results"),
        ["sale.cart"] = ("الفاتورة", "Current sale"),
        ["sale.cartEmpty"] = ("الفاتورة فارغة. اضغط F2 للبحث.", "The sale is empty. Press F2 to search."),
        ["sale.customer"] = ("العميل (F3)", "Customer (F3)"),
        ["sale.walkIn"] = ("عميل نقدي", "Walk-in customer"),
        ["sale.discount"] = ("خصم (F4)", "Discount (F4)"),
        ["sale.subtotal"] = ("الإجمالي قبل الخصم", "Subtotal"),
        ["sale.total"] = ("المطلوب", "Total due"),
        ["sale.tendered"] = ("المدفوع", "Tendered"),
        ["sale.change"] = ("الباقي", "Change"),
        ["sale.payment"] = ("الدفع", "Payment"),
        ["sale.method"] = ("طريقة الدفع", "Payment method"),
        ["sale.method.cash"] = ("نقدي", "Cash"),
        ["sale.method.card"] = ("بطاقة", "Card"),
        ["sale.method.insurance"] = ("تأمين", "Insurance"),
        ["sale.pay"] = ("دفع (F9)", "Pay (F9)"),
        ["sale.hold"] = ("تعليق (F8)", "Hold (F8)"),
        ["sale.resume"] = ("استرجاع المعلّقة", "Resume held"),
        ["sale.clear"] = ("إلغاء الفاتورة", "Void sale"),
        ["sale.remove"] = ("حذف السطر", "Remove line"),
        ["sale.alternatives"] = ("البدائل (F6)", "Alternatives (F6)"),
        ["sale.noAlternatives"] = ("لا توجد بدائل مسجلة لهذا الصنف.", "No alternatives recorded for this product."),
        ["sale.noStock"] = ("لا يوجد رصيد متاح من هذا الصنف.", "This product has no sellable stock."),
        ["sale.noResults"] = ("لا توجد أصناف مطابقة.", "No products match this search."),
        ["sale.noShift"] = ("لا توجد وردية مفتوحة.", "No shift is open."),
        ["sale.shiftOpen"] = ("وردية مفتوحة", "Shift open"),
        ["sale.failed"] = ("تعذر إتمام العملية.", "The operation could not be completed."),
        ["sale.saved"] = ("تم حفظ الفاتورة:", "Sale saved:"),
        ["sale.held"] = ("تم تعليق الفاتورة.", "The sale was held."),
        ["sale.resumed"] = ("تم استرجاع الفاتورة المعلّقة.", "The held sale was resumed."),
        ["sale.receipt"] = ("الإيصال", "Receipt"),
        ["sale.print"] = ("طباعة", "Print"),
        ["sale.printed"] = ("تم إرسال الإيصال للطباعة.", "The receipt was sent to the printer."),
        ["sale.hint"] = ("F2 بحث · F3 عميل · F4 خصم · F6 بدائل · F8 تعليق · F9 دفع · Esc حذف سطر",
                          "F2 search · F3 customer · F4 discount · F6 alternatives · F8 hold · F9 pay · Esc remove line"),
        ["column.batch"] = ("التشغيلة", "Batch"),
        ["column.expiry"] = ("الانتهاء", "Expiry"),
        ["column.qty"] = ("الكمية", "Qty"),
        ["column.lineTotal"] = ("الإجمالي", "Line total"),
        ["receipt.header"] = ("صيدلية النور", "Al Nour Pharmacy"),
        ["receipt.invoice"] = ("فاتورة", "Invoice"),
        ["receipt.date"] = ("التاريخ", "Date"),
        ["receipt.customer"] = ("العميل", "Customer"),
        ["receipt.total"] = ("الإجمالي", "Total"),
        ["receipt.paid"] = ("المدفوع", "Paid"),
        ["receipt.change"] = ("الباقي", "Change")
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
