namespace WalletLedger.Domain;

/// <summary>
/// An amount stored as a whole number of minor units (cents), so there is never any
/// floating-point rounding in the ledger.
/// </summary>
public readonly record struct Money(long Minor, Currency Currency)
{
    /// <summary>
    /// Converts a decimal such as 12.34 into minor units. Fails rather than rounding
    /// when the amount has more decimal places than the currency allows.
    /// </summary>
    public static Result<Money> FromDecimal(decimal amount, Currency currency)
    {
        var factor = Pow10(currency.MinorUnits);
        var scaled = amount * factor;
        if (scaled != decimal.Truncate(scaled))
        {
            return DomainErrors.InvalidAmount($"{currency.Code} amounts can have at most {currency.MinorUnits} decimal places.");
        }

        if (scaled > long.MaxValue / 1000 || scaled < long.MinValue / 1000)
        {
            return DomainErrors.InvalidAmount("Amount is too large.");
        }

        return new Money((long)scaled, currency);
    }

    public static Result<Money> Positive(decimal amount, Currency currency) =>
        amount <= 0 ? DomainErrors.InvalidAmount("Amount must be greater than zero.") : FromDecimal(amount, currency);

    public decimal ToDecimal() => Minor / (decimal)Pow10(Currency.MinorUnits);

    public Money Negate() => this with { Minor = -Minor };

    public override string ToString() => ToDecimal().ToString($"F{Currency.MinorUnits}", System.Globalization.CultureInfo.InvariantCulture) + " " + Currency.Code;

    private static long Pow10(int n)
    {
        long r = 1;
        for (var i = 0; i < n; i++)
        {
            r *= 10;
        }

        return r;
    }
}