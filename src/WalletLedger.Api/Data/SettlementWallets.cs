using WalletLedger.Domain;

namespace WalletLedger.Api.Data;

/// <summary>
/// One settlement wallet per currency, created by the initial migration. It is the other
/// side of every deposit and withdrawal, so the sum of all balances in a currency is always zero.
/// </summary>
public static class SettlementWallets
{
    public static readonly IReadOnlyList<(string Currency, Guid Id)> All =
    [
        ("EUR", new Guid("00000000-0000-0000-0000-00000000e0e0")),
        ("USD", new Guid("00000000-0000-0000-0000-00000000d0d0")),
        ("GBP", new Guid("00000000-0000-0000-0000-00000000b0b0")),
        ("CHF", new Guid("00000000-0000-0000-0000-00000000c0c0")),
        ("JPY", new Guid("00000000-0000-0000-0000-00000000a0a0")),
        ("BHD", new Guid("00000000-0000-0000-0000-00000000f0f0")),
    ];

    public static Guid For(string currency) => All.First(s => s.Currency == currency).Id;

    public static bool Covers(Currency currency) => All.Any(s => s.Currency == currency.Code);
}