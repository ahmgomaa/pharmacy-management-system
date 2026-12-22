using Microsoft.EntityFrameworkCore;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>One line of a journal entry: an account code and where the money sits on it.</summary>
public sealed record JournalLine(string AccountCode, decimal Debit, decimal Credit, string? Description = null);

/// <summary>
/// The books. Every money event the program handles posts one balanced entry - debits equal credits, in the
/// same transaction as the event itself, so a sale that commits cannot leave the ledger behind and a rollback
/// takes both back together. Nothing wrote here before, which is why the trial balance was empty while the till
/// was busy.
/// </summary>
public sealed class JournalWriter(PmsDbContext db)
{
    // The chart the schema seeds. Named here rather than scattered through the writers so a wrong code is one
    // mistake in one place instead of six.
    public const string Cash = "1010";
    public const string Bank = "1020";
    public const string Wallet = "1030";
    public const string AccountsReceivable = "1100";
    public const string Inventory = "1200";
    public const string InputVat = "1300";
    public const string AccountsPayable = "2000";
    public const string OutputVat = "2100";
    public const string SalesRevenue = "4010";
    public const string SalesReturns = "4020";
    public const string CostOfGoodsSold = "5010";
    public const string CashOverShort = "5095";
    public const string RoundingIncome = "4090";
    public const string RoundingExpense = "5090";

    /// <summary>
    /// Posts one entry. The lines are checked before anything is written: an entry whose debits and credits do
    /// not match is a bookkeeping error, and finding it here is cheaper than finding it in the trial balance a
    /// month later.
    /// </summary>
    public async Task<Guid> PostAsync(Guid branchId, Guid userId, string sourceType, Guid sourceId,
        string description, IReadOnlyList<JournalLine> lines, CancellationToken cancellationToken = default)
    {
        var kept = lines.Where(line => line.Debit != 0m || line.Credit != 0m).ToList();
        var debit = kept.Sum(line => line.Debit);
        var credit = kept.Sum(line => line.Credit);

        if (kept.Count == 0)
        {
            throw new InvalidOperationException($"The journal entry for {sourceType} {sourceId} has no lines.");
        }

        if (Math.Round(debit, 2) != Math.Round(credit, 2))
        {
            throw new InvalidOperationException(
                $"The journal entry for {sourceType} {sourceId} does not balance: {debit:0.00} debit against {credit:0.00} credit.");
        }

        var accounts = await db.Database.SqlQuery<AccountRow>($"""
            SELECT account_code AS "Code", id AS "Id" FROM accounts WHERE is_active
            """).ToListAsync(cancellationToken);
        var byCode = accounts.ToDictionary(account => account.Code, account => account.Id, StringComparer.Ordinal);

        foreach (var line in kept)
        {
            if (!byCode.ContainsKey(line.AccountCode))
            {
                throw new InvalidOperationException($"The chart of accounts has no active account {line.AccountCode}.");
            }
        }

        var entryId = Guid.NewGuid();
        var entryNumber = $"JE-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO journal_entries (id, entry_number, branch_id, entry_date, description, source_type, source_id,
                                         status, posted_by, posted_at)
            VALUES ({entryId}, {entryNumber}, {branchId}, {CairoTime.Today}, {description}, {sourceType}, {sourceId},
                    'POSTED', {userId}, NOW())
            """, cancellationToken);

        foreach (var line in kept)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO journal_lines (journal_entry_id, account_id, debit, credit, description)
                VALUES ({entryId}, {byCode[line.AccountCode]}, {line.Debit}, {line.Credit}, {line.Description})
                """, cancellationToken);
        }

        return entryId;
    }

    private sealed record AccountRow(string Code, Guid Id);
}
