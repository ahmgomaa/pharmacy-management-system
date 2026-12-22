using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Customers;

public sealed record CustomerStatementDto(Guid CustomerId, DateOnly From, DateOnly To, decimal OpeningBalance,
    decimal ClosingBalance, decimal TotalDebit, decimal TotalCredit, IReadOnlyList<CustomerStatementLineDto> Items);

public sealed record CustomerStatementLineDto(Guid Id, DateTimeOffset EntryDate, string DocumentType,
    string DocumentNumber, decimal Debit, decimal Credit, decimal BalanceAfter);

public sealed class StatementEntryRow
{
    private readonly Loc _loc;

    public StatementEntryRow(CustomerStatementLineDto line, Loc loc)
    {
        Line = line;
        _loc = loc;
    }

    public CustomerStatementLineDto Line { get; }

    public string DateLabel => Line.EntryDate.ToString("yyyy-MM-dd");

    public string DocumentLabel => string.IsNullOrWhiteSpace(Line.DocumentNumber) ? Line.DocumentType : Line.DocumentNumber;

    public string DebitLabel => Line.Debit == 0 ? string.Empty : _loc.FormatMoney(Line.Debit);

    public string CreditLabel => Line.Credit == 0 ? string.Empty : _loc.FormatMoney(Line.Credit);

    public string BalanceLabel => _loc.FormatMoney(Line.BalanceAfter);
}
