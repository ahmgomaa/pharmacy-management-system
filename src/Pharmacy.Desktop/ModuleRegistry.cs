using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Backup;
using Pharmacy.Desktop.Core.Modules.BasicData;
using Pharmacy.Desktop.Core.Modules.Admin;
using Pharmacy.Desktop.Core.Modules.Cash;
using Pharmacy.Desktop.Core.Modules.Catalog;
using Pharmacy.Desktop.Core.Modules.Customers;
using Pharmacy.Desktop.Core.Modules.Dashboard;
using Pharmacy.Desktop.Core.Modules.Expenses;
using Pharmacy.Desktop.Core.Modules.Patients;
using Pharmacy.Desktop.Core.Modules.Prescriptions;
using Pharmacy.Desktop.Core.Modules.Products;
using Pharmacy.Desktop.Core.Modules.Purchasing;
using Pharmacy.Desktop.Core.Modules.Receiving;
using Pharmacy.Desktop.Core.Modules.Reports;
using Pharmacy.Desktop.Core.Modules.Returns;
using Pharmacy.Desktop.Core.Modules.Sales;
using Pharmacy.Desktop.Core.Modules.Shifts;
using Pharmacy.Desktop.Core.Modules.Expiry;
using Pharmacy.Desktop.Core.Modules.Inventory;
using Pharmacy.Desktop.Core.Modules.StockCount;
using Pharmacy.Desktop.Core.Modules.Suppliers;
using Pharmacy.Desktop.Core.Navigation;
using Pharmacy.Desktop.Views;

using Pharmacy.Desktop.Core.Modules.Receivables;

using Pharmacy.Desktop.Core.Modules.Delivery;

namespace Pharmacy.Desktop;

public static class ModuleRegistry
{
    public static void Register(NavigationService navigation, IApiClient apiClient, Loc loc)
    {
        // The return screen reads and writes the terminal's own tables: the return, the list of them, and the
        // sale a receipt number names. There is no server behind it any more.
        Pharmacy.Desktop.Core.Data.SalesReturnGateway SalesReturnGateway() => new(
            () => new Pharmacy.Infrastructure.Persistence.EfSalesReturnWriteRepository(AppHost.Database.CreateContext()),
            AppHost.Session,
            () => AppHost.Database.CreateContext());

        // The catalogue reads - the products list, the product editor, the customer directory - go to the
        // terminal's own database. One factory, so every screen that reads the catalogue reads it the same way.
        Pharmacy.Desktop.Core.Data.ExpensesGateway ExpensesGateway() => new(
            () => new Pharmacy.Infrastructure.Persistence.EfExpenseReadRepository(AppHost.Database.CreateContext()),
            AppHost.Session);

        Pharmacy.Desktop.Core.Data.CatalogueGateway CatalogueGateway() => new(
            () => new Pharmacy.Infrastructure.Persistence.EfCatalogueRepository(AppHost.Database.CreateContext()),
            AppHost.Session,
            () => AppHost.Database.CreateContext());

        // The patient card finds the sale a prescription is dispensed against, so it reads sales the same way
        // the till writes them: in process when the database is there.
        Pharmacy.Desktop.Core.Data.SaleGateway SaleGatewayForCard() => new(
            () => new Pharmacy.Infrastructure.Persistence.EfSaleRepository(AppHost.Database.CreateContext()),
            AppHost.Session);

        // The backup screen asks the database to dump itself. A copy that carries its own engine has no server
        // to ask, so it dumps and restores with the tools beside that engine; an installed copy asks the API.
        // A pharmacy's backup cannot depend on a server being installed.
        IBackupGateway BackupGateway() => AppHost.Engine is { } engine
            ? new LocalBackupGateway(engine)
            : new BackupApiClient(new System.Net.Http.HttpClient
            {
                BaseAddress = new Uri(AppHost.Config.ApiBaseUrl.TrimEnd('/') + "/"),
                Timeout = TimeSpan.FromMinutes(5)
            }, AppHost.Sessions);

        Pharmacy.Desktop.Core.Data.ShiftGateway ShiftGateway() => new(
            () => new Pharmacy.Infrastructure.Persistence.EfShiftRepository(AppHost.Database.CreateContext()),
            AppHost.Session,
            () => AppHost.Database.CreateContext());

        // The products screen, with the catalogue, the product save and the expiry gateway that blocks a batch.
        Pharmacy.Desktop.Core.Modules.Products.ProductsViewModel ProductsScreen()
        {
            var screen = new Pharmacy.Desktop.Core.Modules.Products.ProductsViewModel(apiClient, loc,
                new Pharmacy.Desktop.Core.Data.CatalogueGateway(
                    () => new Pharmacy.Infrastructure.Persistence.EfCatalogueRepository(AppHost.Database.CreateContext()),
                    AppHost.Session,
                    // The context is what lets the gateway ask the roles table before it answers: the catalogue
                    // read is medicines.view, and preparing a label is medicines.edit, which the server's
                    // endpoints carried and an in-process screen would otherwise lose.
                    () => AppHost.Database.CreateContext()),
                // The product save goes into the database in process: on an installed machine there is no
                // server, and a dialog that only writes through one saves nothing and says nothing.
                new Pharmacy.Desktop.Core.Data.ProductGateway(apiClient,
                    () => AppHost.Database.CreateContext(), AppHost.Session));
            screen.AttachExpiry(new Pharmacy.Desktop.Core.Data.ExpiryGateway(
                () => new Pharmacy.Infrastructure.Persistence.EfExpiryRepository(AppHost.Database.CreateContext()),
                AppHost.Session,
                // The supplier return a batch is claimed back on: the same repository the API wrote it with.
                () => new Pharmacy.Infrastructure.Persistence.EfSupplierReturnWriteRepository(
                    AppHost.Database.CreateContext())));
            return screen;
        }

        navigation.Register(new ScreenDefinition("catalog.medicines", "screen.medicines",
            () => new ProductsView
            {
                DataContext = ProductsScreen()
            }));

        // Inventory -> Import items from a file. The same screen a pharmacy reaches from the menu and the same
        // control the dialog hosts; the write goes to the database in process, because the installed program
        // has no server to post a file to.
        navigation.Register(new ScreenDefinition("catalog.import", "menu.importItems",
            () => new ProductImportView
            {
                DataContext = new ProductImportViewModel(loc,
                    new Pharmacy.Desktop.Core.Data.LocalItemImportGateway(() => AppHost.Database.CreateContext(), AppHost.Session))
            }));

        navigation.Register(new ScreenDefinition("sales.pos", "menu.sales",
            () => new SaleView
            {
                DataContext = SaleScreen()
            }));
        // The customers screen's writes: the same tables the API writes, in process, so a customer saved on
        // this terminal is a customer the till can find at the counter.
        // The expense's write, in process: an expense booked here is money the drawer at this counter accounts
        // for at closing, not a row on a server the shop cannot read.
        Pharmacy.Desktop.Core.Data.ExpenseGateway ExpenseWriter() =>
            new(apiClient,
                () => new Pharmacy.Infrastructure.Persistence.EfExpenseWriteRepository(AppHost.Database.CreateContext()),
                AppHost.Session);

        Pharmacy.Desktop.Core.Data.CustomerGateway CustomerGatewayForScreen() =>
            new(apiClient,
                () => new Pharmacy.Infrastructure.Persistence.EfCustomerWriteRepository(AppHost.Database.CreateContext()),
                AppHost.Session);

        Pharmacy.Desktop.Core.Data.PrescriptionGateway PrescriptionGateway() =>
            new(() => new Pharmacy.Desktop.Core.Data.SqlPrescriptionStore(
                () => AppHost.Database.CreateContext(), AppHost.Session));

        // The till: the sale gateway for the money, and a customer search that reads the terminal's database,
        // because a credit sale has to name a customer and the cashier has to find one at the counter.
        Pharmacy.Desktop.Core.Modules.Sales.SaleViewModel SaleScreen()
        {
            var till = new Pharmacy.Desktop.Core.Modules.Sales.SaleViewModel(apiClient, loc,
                AppHost.Sessions.Current?.FullName ?? string.Empty,
                new Pharmacy.Desktop.Core.Data.SaleGateway(() => new Pharmacy.Infrastructure.Persistence.EfSaleRepository(AppHost.Database.CreateContext()),
                    AppHost.Session,
                    () => new Pharmacy.Infrastructure.Persistence.EfSaleWriteRepository(AppHost.Database.CreateContext()),
                    () => new Pharmacy.Infrastructure.Persistence.EfSaleWriteRepository(AppHost.Database.CreateContext())),
                new Pharmacy.Desktop.Printing.ReceiptScreenOutput(),
                new Pharmacy.Desktop.Core.Data.LostSaleGateway(
                    () => new Pharmacy.Infrastructure.Persistence.EfLostSaleWriteRepository(
                        AppHost.Database.CreateContext()),
                    AppHost.Session));
            var catalogue = CatalogueGateway();
            till.AttachCatalogue(catalogue);
            till.AttachCustomerPicker(new Pharmacy.Desktop.Core.Modules.Sales.CustomerPickerViewModel(apiClient, loc,
                catalogue));
            till.AttachPrescriptionGateway(PrescriptionGateway());
            return till;
        }

        navigation.Register(new ScreenDefinition("sales.returns", "menu.returns",
            () => new ReturnView { DataContext = new ReturnViewModel(apiClient, loc, SalesReturnGateway()) }));
        navigation.Register(new ScreenDefinition("sales.returnsList", "menu.returnsList",
            () => new ReturnsListView
            {
                DataContext = new ReturnsListViewModel(apiClient, loc, null, SalesReturnGateway())
            }));

        navigation.Register(new ScreenDefinition("sales.shift", "menu.shift",
            () => new ShiftView
            {
                DataContext = new ShiftViewModel(apiClient, loc, ShiftGateway(),
                    new Pharmacy.Desktop.Core.Data.DrawerHandoverGateway(
                        () => new Pharmacy.Infrastructure.Persistence.EfDrawerHandoverWriteRepository(
                            AppHost.Database.CreateContext()),
                        AppHost.Session))
            }));

        navigation.Register(new ScreenDefinition("purchases.receiving", "menu.receiving",
            () => new ReceivingView
            {
                DataContext = new ReceivingViewModel(apiClient, loc,
                    new Pharmacy.Desktop.Core.Data.ReceivingGateway(
                        () => new Pharmacy.Infrastructure.Persistence.EfSaleRepository(AppHost.Database.CreateContext()),
                        () => new Pharmacy.Infrastructure.Persistence.EfReceivingRepository(AppHost.Database.CreateContext()),
                        AppHost.Session,
                        () => new Pharmacy.Infrastructure.Persistence.EfReceivingWriteRepository(AppHost.Database.CreateContext())))
            }));

        navigation.Register(new ScreenDefinition("purchases.orders", "menu.purchases",
            () => new OrdersView
            {
                DataContext = new OrdersViewModel(PurchasingGatewayFactory.Create(AppHost.Sessions, AppHost.Config.ApiBaseUrl, () => AppHost.Database.CreateContext(), AppHost.Session.BranchId), apiClient, loc,
                    new Pharmacy.Desktop.Core.Data.CatalogueGateway(
                        () => new Pharmacy.Infrastructure.Persistence.EfCatalogueRepository(AppHost.Database.CreateContext()),
                        AppHost.Session))
            }));
        navigation.Register(new ScreenDefinition("purchases.supplierPayments", "menu.supplierPayments",
            () => new SupplierPaymentsView
            {
                DataContext = new SupplierPaymentsViewModel(apiClient, loc, null,
                    new Pharmacy.Desktop.Core.Data.SupplierPaymentsGateway(
                        () => new Pharmacy.Infrastructure.Persistence.EfSupplierPaymentsRepository(
                            AppHost.Database.CreateContext()),
                        AppHost.Session))
            }));
        // The shortage list is the reorder tab of the orders screen, opened on that tab: the same suggestions,
        // the same supplier grouping and the same editable quantities, so the menu never lands on a placeholder.
        navigation.Register(new ScreenDefinition("inventory.shortages", "menu.shortages",
            () => new OrdersView
            {
                DataContext = new OrdersViewModel(
                    PurchasingGatewayFactory.Create(AppHost.Sessions, AppHost.Config.ApiBaseUrl,
                        () => AppHost.Database.CreateContext(), AppHost.Session.BranchId),
                    apiClient,
                    loc,
                    new Pharmacy.Desktop.Core.Data.CatalogueGateway(
                        () => new Pharmacy.Infrastructure.Persistence.EfCatalogueRepository(AppHost.Database.CreateContext()),
                        AppHost.Session)) { OpenOnReorder = true }
            }));
        navigation.Register(new ScreenDefinition("inventory.consumption", "menu.shortageRates",
            () => new ConsumptionRatesView { DataContext = new ConsumptionRatesViewModel(apiClient, loc, CatalogueGateway()) }));
        navigation.Register(new ScreenDefinition("customers.master", "menu.customers",
            () => new CustomersView
            {
                DataContext = new CustomersViewModel(apiClient, loc, CatalogueGateway(), CustomerGatewayForScreen())
            }));

        navigation.Register(new ScreenDefinition("customers.receivables", "menu.receivables",
            () => new ReceivablesView
            {
                DataContext = new ReceivablesViewModel(apiClient, loc, CatalogueGateway(), CustomerGatewayForScreen())
            }));

        navigation.Register(new ScreenDefinition("delivery.orders", "menu.delivery",
            () => new DeliveryOrdersView
            {
                DataContext = new DeliveryOrdersViewModel(apiClient, loc,
                    new Pharmacy.Desktop.Core.Data.DeliveryOrdersGateway(
                        () => new Pharmacy.Infrastructure.Persistence.EfDeliveryOrdersRepository(
                            AppHost.Database.CreateContext()),
                        AppHost.Session,
                        () => new Pharmacy.Infrastructure.Persistence.EfDeliveryOrdersWriteRepository(
                            AppHost.Database.CreateContext())))
            }));
        navigation.Register(new ScreenDefinition("clinical.prescriptions", "prescription.title",
            () => new PrescriptionsView
            {
                DataContext = new PrescriptionsViewModel(apiClient, loc, PrescriptionGateway(),
                    new Pharmacy.Desktop.Core.Data.CatalogueGateway(
                        () => new Pharmacy.Infrastructure.Persistence.EfCatalogueRepository(AppHost.Database.CreateContext()),
                        AppHost.Session),
                    new Pharmacy.Desktop.Core.Data.SaleGateway(() => new Pharmacy.Infrastructure.Persistence.EfSaleRepository(AppHost.Database.CreateContext()),
                        AppHost.Session))
            }));
        navigation.Register(new ScreenDefinition("patients.card", "patient.title",
            () => new PatientCardView
            {
                DataContext = new PatientCardViewModel(apiClient, loc, SaleGatewayForCard(),
                    new Pharmacy.Desktop.Core.Data.PatientsGateway(() => new Pharmacy.Desktop.Core.Data.SqlPatientsStore(
                        () => AppHost.Database.CreateContext(), AppHost.Session)))
            }));
        navigation.Register(new ScreenDefinition("system.audit", "audit.title",
            () => new AuditLogView
            {
                DataContext = new Pharmacy.Desktop.Core.Modules.Operations.AuditLogViewModel(loc,
                    new Pharmacy.Desktop.Core.Data.AuditLogGateway(() => AppHost.Database.CreateContext(),
                        AppHost.Session))
            }));
        navigation.Register(new ScreenDefinition("reports.controlled", "report.controlled.title",
            () => new ControlledReportView
            {
                DataContext = new ControlledReportViewModel(apiClient, loc, new Pharmacy.Desktop.Core.Data.PrescriptionGateway(
                    () => new Pharmacy.Desktop.Core.Data.SqlPrescriptionStore(
                        () => AppHost.Database.CreateContext(), AppHost.Session)))
            }));
        navigation.Register(new ScreenDefinition("suppliers.master", "menu.suppliers", () => new SuppliersView
        {
            DataContext = new Pharmacy.Desktop.Core.Modules.Suppliers.SuppliersViewModel(apiClient, loc,
                new Pharmacy.Desktop.Core.Data.SupplierPaymentsGateway(
                    () => new Pharmacy.Infrastructure.Persistence.EfSupplierPaymentsRepository(AppHost.Database.CreateContext()),
                    AppHost.Session))
        }));
        navigation.Register(new ScreenDefinition("finance.cash", "menu.cash",
            () => new CashMovementsView { DataContext = new CashMovementsViewModel(apiClient, loc, ShiftGateway()) }));
        navigation.Register(new ScreenDefinition("finance.expenses", "menu.expenses",
            () => new ExpensesView
            {
                DataContext = new ExpensesViewModel(apiClient, loc, null, ExpensesGateway(), ExpenseWriter(),
                    new Pharmacy.Desktop.Core.Data.SupplierPaymentsGateway(
                        () => new Pharmacy.Infrastructure.Persistence.EfSupplierPaymentsRepository(
                            AppHost.Database.CreateContext()),
                        AppHost.Session))
            }));
        navigation.Register(new ScreenDefinition("dashboard.home", "menu.dashboard",
            () => new DashboardView
            {
                DataContext = new DashboardViewModel(apiClient, loc, null, new Pharmacy.Desktop.Core.Data.ReportsGateway(
                    () => new Pharmacy.Desktop.Core.Data.SqlReportsStore(
                        () => AppHost.Database.CreateContext(), AppHost.Session)))
            }));
        navigation.Register(new ScreenDefinition("reports.center", "menu.reports",
            () => new ReportsView
            {
                DataContext = new ReportsViewModel(apiClient, loc, null, new Pharmacy.Desktop.Core.Data.ReportsGateway(
                    () => new Pharmacy.Desktop.Core.Data.SqlReportsStore(
                        () => AppHost.Database.CreateContext(), AppHost.Session)))
            }));
        navigation.Register(new ScreenDefinition("settings.general", "menu.settings",
            () => new AdminView
            {
                DataContext = new AdminViewModel(apiClient, loc, AppHost.Config.ApiBaseUrl, AppHost.Config.Version,
                    admin: new Pharmacy.Desktop.Core.Data.AdminGateway(() => new Pharmacy.Desktop.Core.Data.SqlAdminStore(
                        () => AppHost.Database.CreateContext(), AppHost.Session), AppHost.Session,
                    () => AppHost.Database.CreateContext()))
            }));
        navigation.Register(new ScreenDefinition("system.backup", "backup.title", () => new BackupView
        {
            DataContext = new BackupViewModel(BackupGateway(), loc)
        }));
        navigation.Register(new ScreenDefinition("inventory.count", "menu.stockcount",
            () => new StockCountView
            {
                DataContext = new StockCountViewModel(loc, AppHost.Sessions.Current?.UserId,
                    new Pharmacy.Desktop.Core.Data.StockCountGateway(
                        () => new Pharmacy.Infrastructure.Persistence.EfStockCountWriteRepository(AppHost.Database.CreateContext()),
                        () => new Pharmacy.Infrastructure.Persistence.EfSaleRepository(AppHost.Database.CreateContext()),
                        AppHost.Session),
                    AppHost.Sessions.Current?.Permissions)
            }));
        navigation.Register(new ScreenDefinition("inventory.expiry", "menu.expiry",
            () => new ExpiryView
            {
                DataContext = new ExpiryViewModel(apiClient, loc, screenId => navigation.Select(screenId),
                    AppHost.Sessions.Current?.Permissions,
                    new Pharmacy.Desktop.Core.Data.ExpiryGateway(
                        () => new Pharmacy.Infrastructure.Persistence.EfExpiryRepository(AppHost.Database.CreateContext()),
                        AppHost.Session,
                        () => new Pharmacy.Infrastructure.Persistence.EfSupplierReturnWriteRepository(
                            AppHost.Database.CreateContext()),
                        () => AppHost.Database.CreateContext()))
            }));
        // The day close: the sheet a pharmacist prints at the end of the day and hands to the accountant, read
        // from the terminal's own tables. Print opens the printer dialog; the capture gets the same sheet as a file.
        navigation.Register(new ScreenDefinition("reports.dayclose", "menu.dayClose",
            () => new DayCloseView
            {
                DataContext = new Pharmacy.Desktop.Core.Modules.DayClose.DayCloseViewModel(loc,
                    new Pharmacy.Infrastructure.Persistence.EfDayCloseRepository(AppHost.Database.CreateContext()),
                    new Pharmacy.Desktop.Printing.DayCloseScreenOutput())
                {
                    BranchId = AppHost.Session?.BranchId ?? Guid.Empty
                }
            }));

        navigation.Register(new ScreenDefinition("help.about", "menu.about", () => new PlaceholderView()));

        // The basic data screens keep the lists the whole program is built on: companies, categories, shelves,
        // doctors, couriers and the pharmacy's own bank and wallet accounts. The server they asked for is gone
        // from the finished program, so they read and write the terminal's database and ask it for the
        // permission at the moment of the write.
        Pharmacy.Desktop.Core.Modules.BasicData.IBasicDataGateway BasicDataGateway() =>
            new Pharmacy.Desktop.Core.Data.InProcessBasicDataGateway(
                () => AppHost.Database.CreateContext(), AppHost.Session);

        // The purchase invoices: the list of what the pharmacy has been given, and the editor behind
        // purchases.edit. It reads and writes the terminal's own database.
        navigation.Register(new ScreenDefinition("purchases.invoices", "menu.purchaseInvoices",
            () => new PurchaseInvoicesView
            {
                DataContext = new Pharmacy.Desktop.Core.Modules.Purchasing.PurchaseInvoicesViewModel(
                    new Pharmacy.Desktop.Core.Data.PurchaseInvoiceGateway(
                        () => new Pharmacy.Infrastructure.Persistence.EfPurchaseInvoiceRepository(AppHost.Database.CreateContext()),
                        AppHost.Session),
                    loc,
                    AppHost.Session?.UserName)
            }));

        navigation.Register(new ScreenDefinition("basicdata.companies", "menu.basicdata.companies",
            () => new CompaniesView { DataContext = new CompaniesViewModel(BasicDataGateway(), loc) }));
        navigation.Register(new ScreenDefinition("basicdata.categories", "menu.basicdata.categories",
            () => new CategoriesView { DataContext = new CategoriesViewModel(BasicDataGateway(), loc) }));
        navigation.Register(new ScreenDefinition("basicdata.locations", "menu.basicdata.locations",
            () => new StorageLocationsView { DataContext = new StorageLocationsViewModel(BasicDataGateway(), loc) }));
        navigation.Register(new ScreenDefinition("basicdata.doctors", "menu.basicdata.doctors",
            () => new DoctorsView { DataContext = new DoctorsViewModel(BasicDataGateway(), loc) }));
        navigation.Register(new ScreenDefinition("basicdata.couriers", "menu.basicdata.couriers",
            () => new CouriersView { DataContext = new CouriersViewModel(BasicDataGateway(), loc) }));
        navigation.Register(new ScreenDefinition("basicdata.accounts", "menu.basicdata.accounts",
            () => new PaymentAccountsView { DataContext = new PaymentAccountsViewModel(BasicDataGateway(), loc) }));
    }
}
