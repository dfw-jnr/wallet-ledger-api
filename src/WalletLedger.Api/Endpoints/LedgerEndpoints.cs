using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

using WalletLedger.Api.Data;
using WalletLedger.Api.Infrastructure;
using WalletLedger.Api.Services;
using WalletLedger.Domain;

namespace WalletLedger.Api.Endpoints;

public static class LedgerEndpoints
{
    private const string IdempotencyHeader = "Idempotency-Key";

    public static void MapLedgerEndpoints(this IEndpointRouteBuilder app)
    {
        var v1 = app.MapGroup("/v1");

        var wallets = v1.MapGroup("/wallets").WithTags("Wallets");
        wallets.MapPost("/", OpenWallet).WithSummary("Open a wallet for a customer in one currency");
        wallets.MapGet("/", ListWallets).WithSummary("List a customer's wallets");
        wallets.MapGet("/{id:guid}", GetWallet).WithName("GetWallet").WithSummary("Get a wallet and its balance");
        wallets.MapPost("/{id:guid}/freeze", (Guid id, LedgerDbContext db, CancellationToken ct) => SetStatus(id, freeze: true, db, ct))
            .WithSummary("Freeze a wallet: no money can move in or out");
        wallets.MapPost("/{id:guid}/unfreeze", (Guid id, LedgerDbContext db, CancellationToken ct) => SetStatus(id, freeze: false, db, ct))
            .WithSummary("Unfreeze a wallet");
        wallets.MapPost("/{id:guid}/deposits", Deposit).WithSummary("Add money from outside (e.g. a card top-up)");
        wallets.MapPost("/{id:guid}/withdrawals", Withdraw).WithSummary("Send money out (e.g. a bank payout)");
        wallets.MapGet("/{id:guid}/statement", Statement).WithSummary("Ledger entries with running balance, newest first");

        var transactions = v1.MapGroup("/transactions").WithTags("Transactions");
        transactions.MapGet("/{id:guid}", GetTransaction).WithName("GetTransaction").WithSummary("Get a transaction and its entries");
        transactions.MapPost("/{id:guid}/reversal", Reverse).WithSummary("Reverse a transaction by posting the opposite entries");

        v1.MapPost("/transfers", Transfer).WithTags("Transactions").WithSummary("Move money between two wallets of the same currency");
        v1.MapGet("/ledger/integrity", Integrity).WithTags("Ledger").WithSummary("Check that the books balance");
    }

    private static async Task<IResult> OpenWallet(OpenWalletRequest body, LedgerDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var owner = body.OwnerId?.Trim();
        if (string.IsNullOrEmpty(owner) || owner.Length > 64 || owner.StartsWith("system:", StringComparison.Ordinal))
        {
            return Problems.Validation("invalid_owner", "ownerId is required, at most 64 characters, and may not start with 'system:'.");
        }

        if (!Currency.TryGet(body.Currency, out var currency))
        {
            return Problems.From(DomainErrors.UnsupportedCurrency(body.Currency));
        }

        var wallet = Wallet.Open(owner, currency, clock.GetUtcNow());
        db.Wallets.Add(wallet);
        await db.SaveChangesAsync(ct);
        return Results.CreatedAtRoute("GetWallet", new { id = wallet.Id }, WalletResponse.From(wallet));
    }

    private static async Task<IResult> ListWallets([FromQuery] string ownerId, LedgerDbContext db, CancellationToken ct)
    {
        var list = await db.Wallets.AsNoTracking().Where(w => w.OwnerId == ownerId && !w.IsSystem)
            .OrderBy(w => w.CreatedAt).ToListAsync(ct);
        return Results.Ok(list.Select(WalletResponse.From));
    }

    private static async Task<IResult> GetWallet(Guid id, LedgerDbContext db, CancellationToken ct)
    {
        var wallet = await db.Wallets.AsNoTracking().SingleOrDefaultAsync(w => w.Id == id, ct);
        return wallet is null ? Problems.From(DomainErrors.WalletNotFound(id)) : Results.Ok(WalletResponse.From(wallet));
    }

    private static async Task<IResult> SetStatus(Guid id, bool freeze, LedgerDbContext db, CancellationToken ct)
    {
        var wallet = await db.Wallets.SingleOrDefaultAsync(w => w.Id == id && !w.IsSystem, ct);
        if (wallet is null)
        {
            return Problems.From(DomainErrors.WalletNotFound(id));
        }

        if (freeze)
        {
            wallet.Freeze();
        }
        else
        {
            wallet.Unfreeze();
        }

        await db.SaveChangesAsync(ct);
        return Results.Ok(WalletResponse.From(wallet));
    }

    private static Task<IResult> Deposit(Guid id, AmountRequest body, HttpContext http, LedgerService ledger, CancellationToken ct) =>
        Post(http, body.Reference, key => ledger.DepositAsync(id, body.Amount, body.Reference, key, ct));

    private static Task<IResult> Withdraw(Guid id, AmountRequest body, HttpContext http, LedgerService ledger, CancellationToken ct) =>
        Post(http, body.Reference, key => ledger.WithdrawAsync(id, body.Amount, body.Reference, key, ct));

    private static Task<IResult> Transfer(TransferRequest body, HttpContext http, LedgerService ledger, CancellationToken ct) =>
        Post(http, body.Reference, key => ledger.TransferAsync(body.SourceWalletId, body.DestinationWalletId, body.Amount, body.Reference, key, ct));

    private static Task<IResult> Reverse(Guid id, ReversalRequest? body, HttpContext http, LedgerService ledger, CancellationToken ct) =>
        Post(http, body?.Reason, key => ledger.ReverseAsync(id, body?.Reason, key, ct));

    /// <summary>Shared handling for every money movement: header and reference checks, then 201 or a replayed 200.</summary>
    private static async Task<IResult> Post(HttpContext http, string? reference, Func<string, Task<Result<PostingOutcome>>> run)
    {
        var key = http.Request.Headers[IdempotencyHeader].ToString().Trim();
        if (key.Length is 0 or > 100)
        {
            return Problems.Validation("idempotency_key_required", $"Send a unique {IdempotencyHeader} header (1-100 characters) so retries are safe.");
        }

        if (reference is { Length: > 140 })
        {
            return Problems.Validation("invalid_reference", "reference can be at most 140 characters.");
        }

        var result = await run(key);
        if (!result.IsSuccess)
        {
            return Problems.From(result.Error!);
        }

        var response = TransactionResponse.From(result.Value.Transaction);
        if (result.Value.Replayed)
        {
            http.Response.Headers["Idempotent-Replayed"] = "true";
            return Results.Ok(response);
        }

        return Results.CreatedAtRoute("GetTransaction", new { id = response.Id }, response);
    }

    private static async Task<IResult> GetTransaction(Guid id, LedgerDbContext db, CancellationToken ct)
    {
        var tx = await db.Transactions.AsNoTracking().Include(t => t.Entries).SingleOrDefaultAsync(t => t.Id == id, ct);
        return tx is null ? Problems.From(DomainErrors.TransactionNotFound(id)) : Results.Ok(TransactionResponse.From(tx));
    }

    private static async Task<IResult> Statement(Guid id, LedgerDbContext db, CancellationToken ct, [FromQuery] long? cursor = null, [FromQuery] int limit = 50)
    {
        var wallet = await db.Wallets.AsNoTracking().SingleOrDefaultAsync(w => w.Id == id, ct);
        if (wallet is null)
        {
            return Problems.From(DomainErrors.WalletNotFound(id));
        }

        limit = Math.Clamp(limit, 1, 200);
        var rows = await (
                from e in db.Entries.AsNoTracking()
                join t in db.Transactions.AsNoTracking() on e.TransactionId equals t.Id
                where e.WalletId == id && (cursor == null || e.Sequence < cursor)
                orderby e.Sequence descending
                select new { e.Sequence, e.TransactionId, t.Type, e.Amount, e.BalanceAfter, t.Reference, e.CreatedAt })
            .Take(limit + 1)
            .ToListAsync(ct);

        var currency = wallet.Currency;
        var items = rows.Take(limit).Select(r => new StatementLine(
            r.Sequence, r.TransactionId, r.Type.ToString(), new Money(r.Amount, currency).ToDecimal(),
            new Money(r.BalanceAfter, currency).ToDecimal(), r.Reference, r.CreatedAt)).ToList();
        long? next = rows.Count > limit ? items[^1].Sequence : null;
        return Results.Ok(new StatementResponse(id, wallet.CurrencyCode, items, next));
    }

    /// <summary>
    /// Three checks that must always hold in a double-entry ledger:
    /// every currency sums to zero, every wallet balance equals the sum of its entries,
    /// and every transaction's entries sum to zero.
    /// </summary>
    private static async Task<IResult> Integrity(LedgerDbContext db, CancellationToken ct)
    {
        var totals = await db.Wallets.GroupBy(w => w.CurrencyCode)
            .Select(g => new { Currency = g.Key, Total = g.Sum(w => w.Balance) }).ToListAsync(ct);
        var outOfSync = await db.Wallets
            .CountAsync(w => w.Balance != (db.Entries.Where(e => e.WalletId == w.Id).Sum(e => (long?)e.Amount) ?? 0), ct);
        var unbalanced = await db.Entries.GroupBy(e => e.TransactionId).CountAsync(g => g.Sum(e => e.Amount) != 0, ct);

        var currencies = totals.Select(t => new CurrencyTotal(t.Currency, new Money(t.Total, Currency.Get(t.Currency)).ToDecimal())).ToList();
        var balanced = totals.All(t => t.Total == 0) && outOfSync == 0 && unbalanced == 0;
        return Results.Ok(new IntegrityReport(balanced, currencies, outOfSync, unbalanced));
    }
}