namespace Pharmacy.Application.Abstractions;

/// <summary>One line of a customer's credit ledger, as the receivables screen reads it.</summary>
public sealed record ReceivableLedgerLine(Guid CustomerId, string CustomerCode, string FullName, string? Phone,
    decimal CreditLimit, bool IsBlacklisted, DateTimeOffset EntryDate, decimal Debit, decimal Credit);

/// <summary>What one customer owes, aged into the buckets the pharmacy chases by.</summary>
public sealed record ReceivableSummary(Guid CustomerId, string CustomerCode, string FullName, string? Phone,
    decimal Balance, decimal CreditLimit, bool IsBlacklisted, DateTimeOffset OldestOpenDate, int DaysOutstanding,
    decimal Current, decimal Days31To60, decimal Days61To90, decimal Over90);

/// <summary>
/// The receivables arithmetic: a payment pays down the oldest invoice first, and what is left is aged from the
/// day it was raised. One implementation, used by the server and by the terminal's own database, so the two
/// cannot disagree about what a customer owes.
/// </summary>
public static class ReceivablesCalculator
{
    public static IReadOnlyList<ReceivableSummary> Compute(IReadOnlyList<ReceivableLedgerLine> lines,
        DateTimeOffset today)
    {
        var customers = new List<ReceivableSummary>();

        foreach (var group in lines.GroupBy(x => x.CustomerId))
        {
            var open = new List<(DateTimeOffset Date, decimal Remaining)>();
            foreach (var line in group.OrderBy(x => x.EntryDate))
            {
                if (line.Debit > 0)
                {
                    open.Add((line.EntryDate, line.Debit));
                    continue;
                }

                // Oldest first: a payment settles the invoice the pharmacy has waited longest for.
                var toApply = line.Credit;
                for (var index = 0; index < open.Count && toApply > 0; index++)
                {
                    var applied = Math.Min(open[index].Remaining, toApply);
                    open[index] = (open[index].Date, open[index].Remaining - applied);
                    toApply -= applied;
                }
            }

            var outstanding = open.Where(x => x.Remaining > 0).ToList();
            var balance = outstanding.Sum(x => x.Remaining);
            if (balance <= 0)
            {
                continue;
            }

            var first = group.First();
            // Whole days, because the buckets are 0-30, 31-60, 61-90 and 90+: a fractional age of 30.5 days used
            // to fall in no bucket at all and the bucket totals came out below the balance.
            decimal Bucket(int minDays, int maxDays) => outstanding
                .Where(x =>
                {
                    var age = (int)(today - x.Date).TotalDays;
                    return age >= minDays && age <= maxDays;
                })
                .Sum(x => x.Remaining);

            var oldest = outstanding.Min(x => x.Date);
            customers.Add(new ReceivableSummary(first.CustomerId, first.CustomerCode, first.FullName, first.Phone,
                balance, first.CreditLimit, first.IsBlacklisted, oldest, (int)(today - oldest).TotalDays,
                Bucket(0, 30), Bucket(31, 60), Bucket(61, 90), Bucket(91, 36500)));
        }

        return customers.OrderByDescending(x => x.Balance).ToList();
    }
}
