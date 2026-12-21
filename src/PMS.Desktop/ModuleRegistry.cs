using PMS.Desktop.Core.Infrastructure;
using PMS.Desktop.Core.Localization;
using PMS.Desktop.Core.Modules.Catalog;
using PMS.Desktop.Core.Navigation;
using PMS.Desktop.Views;

namespace PMS.Desktop;

public static class ModuleRegistry
{
    public static void Register(NavigationService navigation, IMedicinesGateway medicinesGateway, Loc loc)
    {
        navigation.Register(new ScreenDefinition("catalog.medicines", "screen.medicines",
            () => new MedicinesView { DataContext = new MedicinesViewModel(medicinesGateway, loc) }));

        navigation.Register(new ScreenDefinition("sales.pos", "menu.sales", () => new PlaceholderView()));
        navigation.Register(new ScreenDefinition("purchases.orders", "menu.purchases", () => new PlaceholderView()));
        navigation.Register(new ScreenDefinition("inventory.shortages", "menu.shortages", () => new PlaceholderView()));
        navigation.Register(new ScreenDefinition("customers.master", "menu.customers", () => new PlaceholderView()));
        navigation.Register(new ScreenDefinition("suppliers.master", "menu.suppliers", () => new PlaceholderView()));
        navigation.Register(new ScreenDefinition("finance.cash", "menu.finance", () => new PlaceholderView()));
        navigation.Register(new ScreenDefinition("reports.center", "menu.reports", () => new PlaceholderView()));
        navigation.Register(new ScreenDefinition("settings.general", "menu.settings", () => new PlaceholderView()));
    }
}
