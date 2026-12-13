using System.Security.Cryptography;
using System.Text;

using Microsoft.EntityFrameworkCore;

using Npgsql;

using WalletLedger.Api.Data;
using WalletLedger.Domain;

namespace WalletLedger.Api.Services;

/// <summary>A posted transaction, and whether it was replayed from an earlier request with the same Idempotency-Key.</summary>
public sealed record PostingOutcome(LedgerTransaction Transaction, bool Replayed);

/// <summary>
/// Runs every money movement the same way:
/// 1. If the Idempotency-Key was seen before, return the original result (or reject a different body).
/// 2. Open a database transaction and lock the wallets involved with SELECT ... FOR UPDATE,
///    always in id order so two opposite transfers cannot deadlock.
/// 3. Apply the double-entry rules from the domain, save, commit.
/// </summary>
public sealed partial class LedgerService(LedgerDbContext db, TimeProvider clock, ILogger<LedgerService> logger)
{
    public Task<Result<PostingOutcome>> DepositAsync(Guid walletId, decimal amount, string? reference, string idempotencyKey, CancellationToken ct) =>
        ExecuteAsync(
            idempotencyKey,
            Hash("deposit", walletId, amount, reference),
            async () => (await CurrencyOf(walletId, ct)).Then(c => Result<IReadOnlyList<Guid>>.From([walletId, SettlementWallets.For(c)])),
            (w, ctx) => Task.FromResult(Ledger.Deposit(w[SettlementWallets.For(w[walletId].CurrencyCode)], w[walletId], amount, ctx with { Reference = reference })),
            ct);

    public Task<Result<PostingOutcome>> WithdrawAsync(Guid walletId, decimal amount, string? reference, string idempotencyKey, CancellationToken ct) =>
        ExecuteAsync(
            idempotencyKey,
            Hash("withdrawal", walletId, amount, reference),
            async () => (await CurrencyOf(walletId, ct)).Then(c => Result<IReadOnlyList<Guid>>.From([walletId, SettlementWallets.For(c)])),
            (w, ctx) => Task.FromResult(Ledger.Withdraw(w[walletId], w[SettlementWallets.For(w[walletId].CurrencyCode)], amount, ctx with { Reference = reference })),
            ct);

    public Task<Result<PostingOutcome>> TransferAsync(Guid sourceId, Guid destinationId, decimal amount, string? reference, string idempotencyKey, CancellationToken ct) =>
        ExecuteAsync(
            idempotencyKey,
            Hash("transfer", sourceId, destinationId, amount, reference),
            () => Task.FromResult(sourceId == destinationId ? DomainErrors.SameWallet() : Result<IReadOnlyList<Guid>>.From([sourceId, destinationId])),
            (w, ctx) => Task.FromResult(Ledger.Transfer(w[sourceId], w[destinationId], amount, ctx with { Reference = reference })),
            ct);

    public Task<Result<PostingOutcome>> ReverseAsync(Guid transactionId, string? reason, string idempotencyKey, CancellationToken ct) =>
        ExecuteAsync(
            idempotencyKey,
            Hash("reversal", transactionId, reason),
            async () =>
            {
                var ids = await db.Entries.Where(e => e.TransactionId == transactionId).Select(e => e.WalletId).ToListAsync(ct);
                return ids.Count == 0 ? DomainErrors.TransactionNotFound(transactionId) : Result<IReadOnlyList<Guid>>.From(ids);
            },
            async (w, ctx) =>
            {
                // Lock the original too, so two reversal requests cannot both pass the "already reversed" check.
                var original = await db.Transactions.FromSql($"SELECT * FROM ledger_transactions WHERE id = {transactionId} FOR UPDATE")
                    .Include(t => t.Entries).SingleAsync(ct);
                return Ledger.Reverse(original, w, ctx with { Reference = reason ?? $"Reversal of {transactionId}" });
            },
            ct);

    private async Task<Result<PostingOutcome>> ExecuteAsync(
        string idempotencyKey,
        string requestHash,
        Func<Task<Result<IReadOnlyList<Guid>>>> walletIds,
        Func<IReadOnlyDictionary<Guid, Wallet>, PostingContext, Task<Result<LedgerTransaction>>> post,
        CancellationToken ct)
    {
        var previous = await Replay(idempotencyKey, requestHash, ct);
        if (previous is not null)
        {
            return previous.Value;
        }

        var ids = await walletIds();
        if (!ids.IsSuccess)
        {
            return ids.Error!;
        }

        await using var dbTx = await db.Database.BeginTransactionAsync(ct);
        var lockIds = ids.Value.Distinct().ToArray();
        var wallets = await db.Wallets
            .FromSql($"SELECT * FROM wallets WHERE id = ANY({lockIds}) ORDER BY id FOR UPDATE")
            .ToDictionaryAsync(w => w.Id, ct);
        var missing = lockIds.FirstOrDefault(id => !wallets.ContainsKey(id));
        if (missing != Guid.Empty)
        {
            return DomainErrors.WalletNotFound(missing);
        }

        var ctx = new PostingContext(null, idempotencyKey, requestHash, clock.GetUtcNow());
        var posted = await post(wallets, ctx);
        if (!posted.IsSuccess)
        {
            return posted.Error!;
        }

        db.Transactions.Add(posted.Value);
        try
        {
            await db.SaveChangesAsync(ct);
            await dbTx.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg)
        {
            // Another request with the same key (or a second reversal) won the race.
            await dbTx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            LogRaceResolved(logger, pg.ConstraintName);
            var winner = await Replay(idempotencyKey, requestHash, ct);
            if (winner is not null)
            {
                return winner.Value;
            }

            throw;
        }

        LogPosted(logger, posted.Value.Type, posted.Value.Id, posted.Value.Amount);
        return new PostingOutcome(posted.Value, Replayed: false);
    }

    private async Task<Result<PostingOutcome>?> Replay(string idempotencyKey, string requestHash, CancellationToken ct)
    {
        var existing = await db.Transactions.AsNoTracking().Include(t => t.Entries)
            .SingleOrDefaultAsync(t => t.IdempotencyKey == idempotencyKey, ct);
        if (existing is null)
        {
            return null;
        }

        return existing.RequestHash == requestHash
            ? new PostingOutcome(existing, Replayed: true)
            : DomainErrors.IdempotencyKeyReused();
    }

    private async Task<Result<string>> CurrencyOf(Guid walletId, CancellationToken ct)
    {
        var currency = await db.Wallets.Where(w => w.Id == walletId).Select(w => w.CurrencyCode).SingleOrDefaultAsync(ct);
        return currency is null ? DomainErrors.WalletNotFound(walletId) : currency;
    }

    private static string Hash(params object?[] parts)
    {
        var text = string.Join('|', parts.Select(p => p switch
        {
            decimal d => d.ToString("0.############", System.Globalization.CultureInfo.InvariantCulture),
            null => "",
            _ => p.ToString(),
        }));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Posted {Type} {TransactionId} for {Amount} minor units")]
    private static partial void LogPosted(ILogger logger, TransactionType type, Guid transactionId, long amount);

    [LoggerMessage(Level = LogLevel.Information, Message = "Unique violation on {Constraint}; resolved as an idempotent replay")]
    private static partial void LogRaceResolved(ILogger logger, string? constraint);
}