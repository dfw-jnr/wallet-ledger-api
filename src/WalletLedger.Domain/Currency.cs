namespace WalletLedger.Domain;

/// <summary>An ISO 4217 currency and how many minor units (decimal places) it uses.</summary>
public sealed record Currency(string Code, int MinorUnits)
{
    private static readonly Dictionary<string, Currency> Supported = new(StringComparer.OrdinalIgnoreCase)
    {
        ["EUR"] = new("EUR", 2),
        ["USD"] = new("USD", 2),
        ["GBP"] = new("GBP", 2),
        ["CHF"] = new("CHF", 2),
        ["JPY"] = new("JPY", 0),
        ["BHD"] = new("BHD", 3),
    };

    public static IReadOnlyCollection<string> Codes => Supported.Keys;

    public static bool TryGet(string? code, out Currency currency)
    {
        if (code is not null && Supported.TryGetValue(code.Trim(), out var found))
        {
            currency = found;
            return true;
        }

        currency = null!;
        return false;
    }

    public static Currency Get(string code) =>
        TryGet(code, out var currency) ? currency : throw new ArgumentException($"Unsupported currency '{code}'.", nameof(code));

    public override string ToString() => Code;
}