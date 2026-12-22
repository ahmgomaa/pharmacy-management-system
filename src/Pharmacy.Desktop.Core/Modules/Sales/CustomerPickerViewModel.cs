using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Sales;

/// <summary>The customer the till puts a credit sale on. Searches the same list the customers screen shows.</summary>
public sealed class CustomerPickerViewModel
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;

    public CustomerPickerViewModel(IApiClient apiClient, Loc loc)
    {
        _apiClient = apiClient;
        _loc = loc;
    }

    public string SearchText { get; set; } = string.Empty;

    public ObservableCollection<CustomerDto> Rows { get; } = new();

    public async Task SearchAsync()
    {
        Rows.Clear();
        var result = await _apiClient.GetCustomersAsync(SearchText, CancellationToken.None);
        if (result.Value is null)
        {
            return;
        }

        foreach (var customer in result.Value)
        {
            Rows.Add(customer);
        }
    }
}
