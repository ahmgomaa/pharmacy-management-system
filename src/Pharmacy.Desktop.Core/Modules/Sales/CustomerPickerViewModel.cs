using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Sales;

/// <summary>
/// The customer the till puts a sale on. It reads the terminal's own database first: the till has to find a
/// customer at the counter with no server, and a credit sale that cannot name its customer is refused.
/// </summary>
public sealed class CustomerPickerViewModel
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private readonly CatalogueGateway? _catalogue;

    public CustomerPickerViewModel(IApiClient apiClient, Loc loc, CatalogueGateway? catalogue = null)
    {
        _apiClient = apiClient;
        _loc = loc;
        _catalogue = catalogue;
    }

    public string SearchText { get; set; } = string.Empty;

    public ObservableCollection<CustomerDto> Rows { get; } = new();

    public bool HasRows => Rows.Count > 0;

    public async Task SearchAsync()
    {
        Rows.Clear();

        // The database answers first. The server is only for a copy that still points at one.
        IReadOnlyList<CustomerDto>? local = null;
        if (_catalogue is { } catalogue
            && await catalogue.SearchCustomersAsync(SearchText, 50, CancellationToken.None) is { } found)
        {
            local = found.Select(row => new CustomerDto(row.Id, row.CustomerCode, row.FullName, row.Phone,
                row.Address, row.CreditLimit, row.IsActive, row.RowVersion, row.IsBlacklisted)).ToList();
        }

        var result = local is not null
            ? ApiResult<IReadOnlyList<CustomerDto>>.Ok(local, 200)
            : await _apiClient.GetCustomersAsync(SearchText, CancellationToken.None);

        if (result.Value is null)
        {
            OnRowsChanged();
            return;
        }

        foreach (var customer in result.Value)
        {
            Rows.Add(customer);
        }

        OnRowsChanged();
    }

    /// <summary>Why the list is empty, when the database did not answer and the server did not either.</summary>
    public string? UnavailableReason => _catalogue?.UnavailableReason;

    private void OnRowsChanged() => RowsChanged?.Invoke();

    public event Action? RowsChanged;
}
