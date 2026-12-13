using WalletLedger.Domain;

namespace WalletLedger.UnitTests;

public class LedgerTests
{
    private static readonly Currency Eur = Currency.Get("EUR");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly Wallet _settlement = Wallet.System(Eur, Guid.NewGuid(), Now);
    private readonly Wallet _alice = Wallet.Open("alice", Eur, Now);
    private readonly Wallet _bob = Wallet.Open("bob", Eur, Now);

    private static PostingContext Ctx(string key = "k") => new("ref", key, "hash", Now);

    private void Fund(Wallet w, decimal amount) => Assert.True(Ledger.Deposit(_settlement, w, amount, Ctx()).IsSuccess);

    [Fact]
    public void Deposit_credits_wallet_and_debits_settlement_so_books_balance()
    {
        var tx = Ledger.Deposit(_settlement, _alice, 50m, Ctx()).Value;

        Assert.Equal(5000, _alice.Balance);
        Assert.Equal(-5000, _settlement.Balance);
        Assert.Equal(0, tx.Entries.Sum(e => e.Amount));
        Assert.Equal(TransactionType.Deposit, tx.Type);
        Assert.Equal(5000, tx.Entries.Single(e => e.WalletId == _alice.Id).BalanceAfter);
    }

    [Fact]
    public void Withdrawal_cannot_overdraw_a_customer_wallet()
    {
        Fund(_alice, 10m);
        var result = Ledger.Withdraw(_alice, _settlement, 10.01m, Ctx());

        Assert.Equal("insufficient_funds", result.Error!.Code);
        Assert.Equal(1000, _alice.Balance); // nothing changed
    }

    [Fact]
    public void Transfer_moves_money_between_wallets()
    {
        Fund(_alice, 100m);
        var tx = Ledger.Transfer(_alice, _bob, 40m, Ctx()).Value;

        Assert.Equal(6000, _alice.Balance);
        Assert.Equal(4000, _bob.Balance);
        Assert.Equal(2, tx.Entries.Count);
        Assert.Equal(0, tx.Entries.Sum(e => e.Amount));
    }

    [Fact]
    public void Transfer_rules()
    {
        Fund(_alice, 100m);
        var usd = Wallet.Open("carol", Currency.Get("USD"), Now);

        Assert.Equal("same_wallet", Ledger.Transfer(_alice, _alice, 1m, Ctx()).Error!.Code);
        Assert.Equal("currency_mismatch", Ledger.Transfer(_alice, usd, 1m, Ctx()).Error!.Code);
        Assert.Equal("invalid_amount", Ledger.Transfer(_alice, _bob, 0m, Ctx()).Error!.Code);
        Assert.Equal("invalid_amount", Ledger.Transfer(_alice, _bob, 0.001m, Ctx()).Error!.Code);
    }

    [Fact]
    public void Frozen_wallets_cannot_send_or_receive()
    {
        Fund(_alice, 100m);
        _bob.Freeze();
        Assert.Equal("wallet_frozen", Ledger.Transfer(_alice, _bob, 1m, Ctx()).Error!.Code);

        _bob.Unfreeze();
        Assert.True(Ledger.Transfer(_alice, _bob, 1m, Ctx()).IsSuccess);
    }

    [Fact]
    public void Reversal_posts_opposite_entries_and_only_once()
    {
        Fund(_alice, 100m);
        var transfer = Ledger.Transfer(_alice, _bob, 30m, Ctx()).Value;
        var wallets = new Dictionary<Guid, Wallet> { [_alice.Id] = _alice, [_bob.Id] = _bob };

        var reversal = Ledger.Reverse(transfer, wallets, Ctx("r1")).Value;

        Assert.Equal(10000, _alice.Balance);
        Assert.Equal(0, _bob.Balance);
        Assert.Equal(transfer.Id, reversal.ReversesTransactionId);
        Assert.Equal(reversal.Id, transfer.ReversedByTransactionId);
        Assert.Equal("already_reversed", Ledger.Reverse(transfer, wallets, Ctx("r2")).Error!.Code);
        Assert.Equal("cannot_reverse_reversal", Ledger.Reverse(reversal, wallets, Ctx("r3")).Error!.Code);
    }

    [Fact]
    public void Reversal_fails_when_the_money_has_already_been_spent()
    {
        Fund(_alice, 100m);
        var transfer = Ledger.Transfer(_alice, _bob, 30m, Ctx()).Value;
        var settlement = _settlement;
        Assert.True(Ledger.Withdraw(_bob, settlement, 30m, Ctx()).IsSuccess);

        var result = Ledger.Reverse(transfer, new Dictionary<Guid, Wallet> { [_alice.Id] = _alice, [_bob.Id] = _bob }, Ctx("r"));

        Assert.Equal("insufficient_funds", result.Error!.Code);
        Assert.Null(transfer.ReversedByTransactionId);
    }

    [Fact]
    public void Reversal_can_pull_money_back_from_a_frozen_wallet()
    {
        Fund(_alice, 100m);
        var transfer = Ledger.Transfer(_alice, _bob, 30m, Ctx()).Value;
        _bob.Freeze();

        Assert.True(Ledger.Reverse(transfer, new Dictionary<Guid, Wallet> { [_alice.Id] = _alice, [_bob.Id] = _bob }, Ctx("r")).IsSuccess);
        Assert.Equal(0, _bob.Balance);
    }

    [Fact]
    public void Settlement_wallet_may_go_negative_but_customers_may_not()
    {
        Assert.True(Ledger.Deposit(_settlement, _alice, 1_000_000m, Ctx()).IsSuccess);
        Assert.Equal(-100_000_000, _settlement.Balance);
    }
}