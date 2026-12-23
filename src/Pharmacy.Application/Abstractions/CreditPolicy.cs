namespace Pharmacy.Application.Abstractions;

/// <summary>
/// What a credit sale has to pass, in one place, because the till and the write kept answering it differently:
/// the till showed a customer the whole limit while the ledger was unread, showed a negative "available" for a
/// customer over their limit, and let a blacklisted customer reach the write before refusing. The till and the
/// write now ask this type in the same order and name the refusal with the same code.
/// </summary>
public static class CreditPolicy
{
    public const string CustomerRequired = "CUSTOMER_REQUIRED";
    public const string CustomerBlacklisted = "CUSTOMER_BLACKLISTED";
    public const string CreditUnknown = "CREDIT_UNKNOWN";
    public const string LimitExceeded = "CREDIT_LIMIT_EXCEEDED";

    public const string CustomerRequiredMessage = "A credit sale needs a customer on the invoice.";
    public const string CustomerBlacklistedMessage = "This customer is blacklisted and cannot buy on credit.";
    public const string CreditUnknownMessage = "The customer's balance could not be read, so no credit can be given.";

    /// <summary>
    /// What the customer has left, never below zero. A customer with a 0 limit who owes 380 has nothing
    /// available, not -380: a negative figure on a counter screen is a number no pharmacist should have to
    /// interpret, and it is not what the pharmacy would ever let them spend.
    /// </summary>
    public static decimal Available(decimal creditLimit, decimal balance) =>
        Math.Max(0m, creditLimit - balance);

    /// <summary>
    /// The first reason this sale cannot go on credit, or null when it can. Order matters: a customer is
    /// refused before anything is read about them, a blacklist is known from the customer row and does not wait
    /// on the ledger, and an unread balance is refused rather than treated as the whole limit.
    /// </summary>
    public static string? Refuse(decimal amount, bool hasCustomer, bool isBlacklisted, decimal? available)
    {
        if (!hasCustomer)
        {
            return CustomerRequired;
        }

        if (isBlacklisted)
        {
            return CustomerBlacklisted;
        }

        if (available is not { } left)
        {
            return CreditUnknown;
        }

        return amount > left ? LimitExceeded : null;
    }
}
