using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Catalog;

public sealed class MedicinesViewModel : ObservableObject
{
    private const int DefaultPageSize = 25;

    private readonly IMedicinesGateway _gateway;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private string? _errorMessage;
    private bool _isBusy;
    private int _page = 1;
    private int _totalCount;
    private string _appliedSearch = string.Empty;

    public MedicinesViewModel(IMedicinesGateway gateway, Loc loc)
    {
        _gateway = gateway;
        _loc = loc;
        Rows = new ObservableCollection<MedicineRow>();
        SearchCommand = new AsyncRelayCommand(() => LoadAsync(1), () => !IsBusy);
        RefreshCommand = new AsyncRelayCommand(() => LoadAsync(Page), () => !IsBusy);
        NextPageCommand = new AsyncRelayCommand(() => LoadAsync(Page + 1), () => !IsBusy && HasNextPage);
        PreviousPageCommand = new AsyncRelayCommand(() => LoadAsync(Page - 1), () => !IsBusy && HasPreviousPage);
    }

    public ObservableCollection<MedicineRow> Rows { get; }

    public AsyncRelayCommand SearchCommand { get; }
    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand NextPageCommand { get; }
    public AsyncRelayCommand PreviousPageCommand { get; }

    public int PageSize { get; private set; } = DefaultPageSize;

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    public int Page
    {
        get => _page;
        private set
        {
            if (SetProperty(ref _page, value))
            {
                RaisePagingChanged();
            }
        }
    }

    public int TotalCount
    {
        get => _totalCount;
        private set
        {
            if (SetProperty(ref _totalCount, value))
            {
                RaisePagingChanged();
            }
        }
    }

    public int PageCount => TotalCount == 0 ? 1 : (int)Math.Ceiling(TotalCount / (double)PageSize);

    public bool HasNextPage => Page < PageCount;

    public bool HasPreviousPage => Page > 1;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                OnPropertyChanged(nameof(IsEmpty));
                SearchCommand.RaiseCanExecuteChanged();
                RefreshCommand.RaiseCanExecuteChanged();
                NextPageCommand.RaiseCanExecuteChanged();
                PreviousPageCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsIdle => !IsBusy;

    public bool IsEmpty => !IsBusy && Rows.Count == 0 && ErrorMessage is null;

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public string PageSummary => $"{_loc["medicines.page"]} {Page} {_loc["medicines.of"]} {PageCount} — {TotalCount} {_loc["medicines.items"]}";

    public async Task LoadAsync(int page)
    {
        if (page < 1)
        {
            page = 1;
        }

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            var result = await _gateway.GetPageAsync(SearchText, page, PageSize, CancellationToken.None);

            if (!result.IsSuccess || result.Value is null)
            {
                Rows.Clear();
                TotalCount = 0;
                ErrorMessage = DescribeError(result);
                return;
            }

            var payload = result.Value;
            Rows.Clear();
            var number = ((payload.Page - 1) * payload.PageSize) + 1;
            foreach (var medicine in payload.Items)
            {
                Rows.Add(new MedicineRow(number++, medicine, _loc));
            }

            PageSize = payload.PageSize <= 0 ? DefaultPageSize : payload.PageSize;
            TotalCount = payload.TotalCount;
            Page = payload.Page;
            _appliedSearch = SearchText;
        }
        catch (HttpRequestException)
        {
            Rows.Clear();
            TotalCount = 0;
            ErrorMessage = _loc["medicines.failed"];
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(PageSummary));
        }
    }

    private string DescribeError(ApiResult<MedicinePage> result)
    {
        var error = result.Error;
        if (error is not null && _loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        if (error is not null && !string.IsNullOrWhiteSpace(error.Message))
        {
            return error.Message!;
        }

        return _loc["medicines.failed"];
    }

    private void RaisePagingChanged()
    {
        OnPropertyChanged(nameof(PageCount));
        OnPropertyChanged(nameof(HasNextPage));
        OnPropertyChanged(nameof(HasPreviousPage));
        OnPropertyChanged(nameof(PageSummary));
        NextPageCommand.RaiseCanExecuteChanged();
        PreviousPageCommand.RaiseCanExecuteChanged();
    }
}
