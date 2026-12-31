namespace Pharmacy.Desktop.Core.Modules.Sales;

public enum SaleKeyAction
{
    None,
    Search,
    Customer,
    Discount,
    Alternatives,
    Hold,
    Pay,
    Prescription,
    RemoveLine,
    Save,
    Confirm,
    LostSale,
    EditInvoice
}

/// <summary>The spec's point-of-sale key map, resolved off Windows so it stays testable.</summary>
public static class SaleKeyMap
{
    public static SaleKeyAction Resolve(string? key) => key switch
    {
        "F2" => SaleKeyAction.Search,
        "F3" => SaleKeyAction.Customer,
        "F4" => SaleKeyAction.Discount,
        "F11" => SaleKeyAction.LostSale,
        "F12" => SaleKeyAction.EditInvoice,
        "F6" => SaleKeyAction.Alternatives,
        "F7" => SaleKeyAction.Prescription,
        "F8" => SaleKeyAction.Hold,
        "F9" => SaleKeyAction.Pay,
        "Enter" => SaleKeyAction.Confirm,
        "F10" => SaleKeyAction.Save,
        "Escape" => SaleKeyAction.Save,
        _ => SaleKeyAction.None
    };
}
