namespace Pharmacy.Domain.Common;

public readonly record struct Money(decimal Amount, string Currency = "EGP")
{
    public static Money Zero => new(0m);

    public Money Round() => new(decimal.Round(Amount, 2, MidpointRounding.AwayFromZero), Currency);
}
