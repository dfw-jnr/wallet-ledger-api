namespace WalletLedger.Domain;

public enum WalletStatus
{
    Active,
    Frozen,
}

/// <summary>
/// A customer wallet, or a system wallet that stands for money outside the ledger
/// (the bank or card scheme). System wallets may go negative; customer wallets may not.
/// </summary>
public sealed class Wallet
{
    private Wallet()
    {
    }

    public Guid Id { get; private set; }

    public string OwnerId { get; private set; } = "";

    public string CurrencyCode { get; private set; } = "";

    public long Balance { get; private set; }

    public WalletStatus Status { get; private set; }

    public bool IsSystem { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Currency Currency => Currency.Get(CurrencyCode);

    public Money BalanceMoney => new(Balance, Currency);

    public static Wallet Open(string ownerId, Currency currency, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        OwnerId = ownerId,
        CurrencyCode = currency.Code,
        Status = WalletStatus.Active,
        CreatedAt = now,
    };

    /// <summary>The settlement wallet for a currency: the other side of every deposit and withdrawal.</summary>
    public static Wallet System(Currency currency, Guid id, DateTimeOffset now) => new()
    {
        Id = id,
        OwnerId = "system:settlement",
        CurrencyCode = currency.Code,
        Status = WalletStatus.Active,
        IsSystem = true,
        CreatedAt = now,
    };

    public void Freeze() => Status = WalletStatus.Frozen;

    public void Unfreeze() => Status = WalletStatus.Active;

    internal Result<long> CanApply(long delta)
    {
        if (Status == WalletStatus.Frozen && !IsSystem)
        {
            return DomainErrors.WalletFrozen(Id);
        }

        if (!IsSystem && Balance + delta < 0)
        {
            return DomainErrors.InsufficientFunds(Id);
        }

        return Balance + delta;
    }

    internal void Apply(long delta) => Balance += delta;
}