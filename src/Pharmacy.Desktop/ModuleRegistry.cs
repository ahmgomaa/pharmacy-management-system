using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.BasicData;
using Pharmacy.Desktop.Core.Modules.Catalog;
using Pharmacy.Desktop.Core.Modules.Customers;
using Pharmacy.Desktop.Core.Modules.Dashboard;
using Pharmacy.Desktop.Core.Modules.Prescriptions;
using Pharmacy.Desktop.Core.Modules.Products;
using Pharmacy.Desktop.Core.Modules.Purchasing;
using Pharmacy.Desktop.Core.Modules.Receiving;
using Pharmacy.Desktop.Core.Modules.Reports;
using Pharmacy.Desktop.Core.Modules.Returns;
using Pharmacy.Desktop.Core.Modules.Sales;
using Pharmacy.Desktop.Core.Modules.Shifts;
using Pharmacy.Desktop.Core.Modules.Expiry;
using Pharmacy.Desktop.Core.Modules.StockCount;
using Pharmacy.Desktop.Core.Navigation;
using Pharmacy.Desktop.Views;

using Pharmacy.Desktop.Core.Modules.Receivables;

namespace Pharmacy.Desktop;

public static class ModuleRegistry
{
    public static void Register(NavigationService navigation, IApiClient apiClient, Loc loc)
    {
        navigation.Register(new ScreenDefinition("catalog.medicines", "screen.medicines",
            () => new ProductsView { DataContext = new ProductsViewModel(apiClient, loc) }));

        navigation.Register(new ScreenDefinition("sales.pos", "menu.sales",
            () => new SaleView { DataContext = new SaleViewModel(apiClient, loc, AppHost.Sessions.Current?.FullName ?? string.Empty) }));
        navigation.Register(new ScreenDefinition("sales.returns", "menu.returns",
            () => new ReturnView { DataContext = new ReturnViewModel(apiClient, loc) }));

        navigation.Register(new ScreenDefinition("sales.shift", "menu.shift",
            () => new ShiftView { DataContext = new ShiftViewModel(apiClient, loc) }));

        navigation.Register(new ScreenDefinition("purchases.receiving", "menu.receiving",
            () => new ReceivingView { DataContext = new ReceivingViewModel(apiClient, loc) }));

        navigation.Register(new ScreenDefinition("purchases.orders", "menu.purchases",
            () => new OrdersView
            {
                DataContext = new OrdersViewModel(PurchasingGatewayFactory.Create(AppHost.Sessions), apiClient, loc)
            }));
        navigation.Register(new ScreenDefinition("inventory.shortages", "menu.shortages", () => new PlaceholderView()));
        navigation.Register(new ScreenDefinition("customers.master", "menu.customers",
            () => new CustomersView { DataContext = new CustomersViewModel(apiClient, loc) }));

        navigation.Register(new ScreenDefinition("customers.receivables", "menu.receivables",
            () => new ReceivablesView { DataContext = new ReceivablesViewModel(apiClient, loc) }));
        navigation.Register(new ScreenDefinition("clinical.prescriptions", "prescription.title",
            () => new PrescriptionsView { DataContext = new PrescriptionsViewModel(apiClient, loc) }));
        navigation.Register(new ScreenDefinition("suppliers.master", "menu.suppliers", () => new PlaceholderView()));
        navigation.Register(new ScreenDefinition("finance.cash", "menu.finance", () => new PlaceholderView()));
        navigation.Register(new ScreenDefinition("dashboard.home", "menu.dashboard",
            () => new DashboardView { DataContext = new DashboardViewModel(apiClient, loc) }));
        navigation.Register(new ScreenDefinition("reports.center", "menu.reports",
            () => new ReportsView { DataContext = new ReportsViewModel(apiClient, loc) }));
        navigation.Register(new ScreenDefinition("settings.general", "menu.settings", () => new PlaceholderView()));
        navigation.Register(new ScreenDefinition("inventory.count", "menu.stockcount",
            () => new StockCountView { DataContext = new StockCountViewModel(apiClient, loc) }));
        navigation.Register(new ScreenDefinition("inventory.expiry", "menu.expiry",
            () => new ExpiryView
            {
                DataContext = new ExpiryViewModel(apiClient, loc, screenId => navigation.Select(screenId),
                    AppHost.Sessions.Current?.Permissions)
            }));
        navigation.Register(new ScreenDefinition("help.about", "menu.about", () => new PlaceholderView()));

        var basicData = BasicDataGatewayFactory.Create(AppHost.Sessions);
        navigation.Register(new ScreenDefinition("basicdata.companies", "menu.basicdata.companies",
            () => new CompaniesView { DataContext = new CompaniesViewModel(basicData, loc) }));
        navigation.Register(new ScreenDefinition("basicdata.categories", "menu.basicdata.categories",
            () => new CategoriesView { DataContext = new CategoriesViewModel(basicData, loc) }));
        navigation.Register(new ScreenDefinition("basicdata.locations", "menu.basicdata.locations",
            () => new StorageLocationsView { DataContext = new StorageLocationsViewModel(basicData, loc) }));
        navigation.Register(new ScreenDefinition("basicdata.doctors", "menu.basicdata.doctors",
            () => new DoctorsView { DataContext = new DoctorsViewModel(basicData, loc) }));
        navigation.Register(new ScreenDefinition("basicdata.couriers", "menu.basicdata.couriers",
            () => new CouriersView { DataContext = new CouriersViewModel(basicData, loc) }));
        navigation.Register(new ScreenDefinition("basicdata.accounts", "menu.basicdata.accounts",
            () => new PaymentAccountsView { DataContext = new PaymentAccountsViewModel(basicData, loc) }));
    }
}
