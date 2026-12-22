using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Customers;

public sealed class CustomerRow
{
    private readonly Loc _loc;

    public CustomerRow(CustomerDto customer, Loc loc)
    {
        Customer = customer;
        _loc = loc;
    }

    public CustomerDto Customer { get; }

    public Guid Id => Customer.Id;

    public int RowVersion => Customer.RowVersion;

    public string Code => Customer.CustomerCode;

    public string Name => Customer.FullName;

    public string Mobile => Customer.Phone ?? string.Empty;

    public string Address => Customer.Address ?? string.Empty;

    public decimal CreditLimit => Customer.CreditLimit;

    public bool IsActive => Customer.IsActive;

    public string ActiveLabel => Customer.IsActive ? _loc["yes"] : _loc["no"];

    public string CreditLabel => _loc.FormatMoney(Customer.CreditLimit);
}
