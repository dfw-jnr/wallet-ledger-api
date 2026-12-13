using System.Net;
using System.Net.Http.Json;

namespace WalletLedger.IntegrationTests;

[Collection(LedgerTestGroup.Name)]
public class LedgerApiTests(LedgerApiFactory factory)
{
    private readonly HttpClient _api = factory.Client();

    private async Task<WalletDto> Open(string currency = "EUR", string? owner = null)
    {
        var res = await _api.PostAsJsonAsync("/v1/wallets", new { ownerId = owner ?? $"cust-{Guid.NewGuid():N}", currency });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<WalletDto>())!;
    }

    private async Task<TransactionDto> Deposit(Guid wallet, decimal amount)
    {
        var res = await _api.PostKeyed($"/v1/wallets/{wallet}/deposits", new { amount, reference = "top-up" });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<TransactionDto>())!;
    }

    private async Task<decimal> Balance(Guid wallet) =>
        (await _api.GetFromJsonAsync<WalletDto>($"/v1/wallets/{wallet}"))!.Balance;

    private static async Task<ProblemDto> Problem(HttpResponseMessage res, HttpStatusCode expected)
    {
        Assert.Equal(expected, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<ProblemDto>())!;
    }

    [Fact]
    public async Task Requests_without_a_valid_api_key_are_rejected()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.Client(apiKey: null).GetAsync("/v1/wallets?ownerId=x")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.Client("wrong").GetAsync("/v1/wallets?ownerId=x")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await factory.Client(apiKey: null).GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await factory.Client(apiKey: null).GetAsync("/openapi/v1.json")).StatusCode);
    }

    [Fact]
    public async Task Open_and_list_wallets()
    {
        var owner = $"cust-{Guid.NewGuid():N}";
        var eur = await Open("EUR", owner);
        await Open("usd", owner);

        Assert.Equal(0m, eur.Balance);
        Assert.Equal("Active", eur.Status);
        var list = await _api.GetFromJsonAsync<List<WalletDto>>($"/v1/wallets?ownerId={owner}");
        Assert.Equal(["EUR", "USD"], list!.Select(w => w.Currency));
    }

    [Fact]
    public async Task Open_wallet_validation()
    {
        Assert.Equal("unsupported_currency", (await Problem(await _api.PostAsJsonAsync("/v1/wallets", new { ownerId = "a", currency = "XYZ" }), HttpStatusCode.BadRequest)).Code);
        Assert.Equal("invalid_owner", (await Problem(await _api.PostAsJsonAsync("/v1/wallets", new { ownerId = "", currency = "EUR" }), HttpStatusCode.BadRequest)).Code);
        Assert.Equal("invalid_owner", (await Problem(await _api.PostAsJsonAsync("/v1/wallets", new { ownerId = "system:x", currency = "EUR" }), HttpStatusCode.BadRequest)).Code);
        Assert.Equal("wallet_not_found", (await Problem(await _api.GetAsync($"/v1/wallets/{Guid.NewGuid()}"), HttpStatusCode.NotFound)).Code);
    }

    [Fact]
    public async Task Deposit_withdraw_and_insufficient_funds()
    {
        var w = await Open();
        var deposit = await Deposit(w.Id, 100m);
        Assert.Equal("Deposit", deposit.Type);
        Assert.Equal(0m, deposit.Entries.Sum(e => e.Amount));

        var ok = await _api.PostKeyed($"/v1/wallets/{w.Id}/withdrawals", new { amount = 30.25m });
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        Assert.Equal(69.75m, await Balance(w.Id));

        var tooMuch = await _api.PostKeyed($"/v1/wallets/{w.Id}/withdrawals", new { amount = 69.76m });
        Assert.Equal("insufficient_funds", (await Problem(tooMuch, HttpStatusCode.UnprocessableEntity)).Code);
        Assert.Equal(69.75m, await Balance(w.Id));
    }

    [Fact]
    public async Task Amount_validation()
    {
        var w = await Open();
        Assert.Equal("invalid_amount", (await Problem(await _api.PostKeyed($"/v1/wallets/{w.Id}/deposits", new { amount = 0 }), HttpStatusCode.BadRequest)).Code);
        Assert.Equal("invalid_amount", (await Problem(await _api.PostKeyed($"/v1/wallets/{w.Id}/deposits", new { amount = 1.001m }), HttpStatusCode.BadRequest)).Code);
        var jpy = await Open("JPY");
        Assert.Equal(HttpStatusCode.Created, (await _api.PostKeyed($"/v1/wallets/{jpy.Id}/deposits", new { amount = 500 })).StatusCode);
    }

    [Fact]
    public async Task Money_movements_require_an_idempotency_key()
    {
        var w = await Open();
        var res = await _api.PostAsJsonAsync($"/v1/wallets/{w.Id}/deposits", new { amount = 5 });
        Assert.Equal("idempotency_key_required", (await Problem(res, HttpStatusCode.BadRequest)).Code);
    }

    [Fact]
    public async Task Retrying_with_the_same_key_returns_the_original_result_without_moving_money_twice()
    {
        var w = await Open();
        var key = Guid.NewGuid().ToString();
        var first = await _api.PostKeyed($"/v1/wallets/{w.Id}/deposits", new { amount = 10m }, key);
        var retry = await _api.PostKeyed($"/v1/wallets/{w.Id}/deposits", new { amount = 10m }, key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal("true", retry.Headers.GetValues("Idempotent-Replayed").Single());
        Assert.Equal((await first.Content.ReadFromJsonAsync<TransactionDto>())!.Id, (await retry.Content.ReadFromJsonAsync<TransactionDto>())!.Id);
        Assert.Equal(10m, await Balance(w.Id));

        var different = await _api.PostKeyed($"/v1/wallets/{w.Id}/deposits", new { amount = 99m }, key);
        Assert.Equal("idempotency_key_reused", (await Problem(different, HttpStatusCode.Conflict)).Code);
    }

    [Fact]
    public async Task Concurrent_retries_with_one_key_post_exactly_once()
    {
        var w = await Open();
        var key = Guid.NewGuid().ToString();
        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            factory.Client().PostKeyed($"/v1/wallets/{w.Id}/deposits", new { amount = 7m }, key)));

        Assert.All(responses, r => Assert.True(r.IsSuccessStatusCode, r.StatusCode.ToString()));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(7m, await Balance(w.Id));
    }

    [Fact]
    public async Task Concurrent_withdrawals_never_overdraw()
    {
        var w = await Open();
        await Deposit(w.Id, 100m);

        // 25 parallel withdrawals of 10 against a balance of 100: exactly 10 may succeed.
        var responses = await Task.WhenAll(Enumerable.Range(0, 25).Select(_ =>
            factory.Client().PostKeyed($"/v1/wallets/{w.Id}/withdrawals", new { amount = 10m })));

        Assert.Equal(10, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(15, responses.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity));
        Assert.Equal(0m, await Balance(w.Id));
    }

    [Fact]
    public async Task Opposite_transfers_at_the_same_time_do_not_deadlock()
    {
        var a = await Open();
        var b = await Open();
        await Deposit(a.Id, 100m);
        await Deposit(b.Id, 100m);

        var calls = Enumerable.Range(0, 20).Select(i => factory.Client().PostKeyed("/v1/transfers", i % 2 == 0
            ? new { sourceWalletId = a.Id, destinationWalletId = b.Id, amount = 1m }
            : new { sourceWalletId = b.Id, destinationWalletId = a.Id, amount = 1m }));
        var responses = await Task.WhenAll(calls);

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal(200m, await Balance(a.Id) + await Balance(b.Id));
        Assert.Equal(100m, await Balance(a.Id));
    }

    [Fact]
    public async Task Transfer_rules()
    {
        var a = await Open();
        var b = await Open();
        var usd = await Open("USD");
        await Deposit(a.Id, 50m);

        var ok = await _api.PostKeyed("/v1/transfers", new { sourceWalletId = a.Id, destinationWalletId = b.Id, amount = 20m, reference = "rent share" });
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        Assert.Equal(30m, await Balance(a.Id));
        Assert.Equal(20m, await Balance(b.Id));

        Assert.Equal("currency_mismatch", (await Problem(await _api.PostKeyed("/v1/transfers", new { sourceWalletId = a.Id, destinationWalletId = usd.Id, amount = 1m }), HttpStatusCode.UnprocessableEntity)).Code);
        Assert.Equal("same_wallet", (await Problem(await _api.PostKeyed("/v1/transfers", new { sourceWalletId = a.Id, destinationWalletId = a.Id, amount = 1m }), HttpStatusCode.BadRequest)).Code);
        Assert.Equal("wallet_not_found", (await Problem(await _api.PostKeyed("/v1/transfers", new { sourceWalletId = a.Id, destinationWalletId = Guid.NewGuid(), amount = 1m }), HttpStatusCode.NotFound)).Code);
    }

    [Fact]
    public async Task Frozen_wallet_blocks_movements_until_unfrozen()
    {
        var w = await Open();
        await Deposit(w.Id, 10m);
        Assert.Equal("Frozen", (await (await _api.PostAsync($"/v1/wallets/{w.Id}/freeze", null)).Content.ReadFromJsonAsync<WalletDto>())!.Status);

        Assert.Equal("wallet_frozen", (await Problem(await _api.PostKeyed($"/v1/wallets/{w.Id}/withdrawals", new { amount = 1m }), HttpStatusCode.UnprocessableEntity)).Code);

        await _api.PostAsync($"/v1/wallets/{w.Id}/unfreeze", null);
        Assert.Equal(HttpStatusCode.Created, (await _api.PostKeyed($"/v1/wallets/{w.Id}/withdrawals", new { amount = 1m })).StatusCode);
    }

    [Fact]
    public async Task Reversal_restores_balances_and_can_only_happen_once()
    {
        var a = await Open();
        var b = await Open();
        await Deposit(a.Id, 80m);
        var transfer = await (await _api.PostKeyed("/v1/transfers", new { sourceWalletId = a.Id, destinationWalletId = b.Id, amount = 25m })).Content.ReadFromJsonAsync<TransactionDto>();

        var reversal = await _api.PostKeyed($"/v1/transactions/{transfer!.Id}/reversal", new { reason = "sent by mistake" });
        Assert.Equal(HttpStatusCode.Created, reversal.StatusCode);
        var dto = await reversal.Content.ReadFromJsonAsync<TransactionDto>();
        Assert.Equal(transfer.Id, dto!.ReversesTransactionId);
        Assert.Equal(80m, await Balance(a.Id));
        Assert.Equal(0m, await Balance(b.Id));

        var original = await _api.GetFromJsonAsync<TransactionDto>($"/v1/transactions/{transfer.Id}");
        Assert.Equal(dto.Id, original!.ReversedByTransactionId);

        Assert.Equal("already_reversed", (await Problem(await _api.PostKeyed($"/v1/transactions/{transfer.Id}/reversal", new { }), HttpStatusCode.Conflict)).Code);
        Assert.Equal("cannot_reverse_reversal", (await Problem(await _api.PostKeyed($"/v1/transactions/{dto.Id}/reversal", new { }), HttpStatusCode.UnprocessableEntity)).Code);
        Assert.Equal("transaction_not_found", (await Problem(await _api.PostKeyed($"/v1/transactions/{Guid.NewGuid()}/reversal", new { }), HttpStatusCode.NotFound)).Code);
    }

    [Fact]
    public async Task Concurrent_reversals_of_one_transaction_reverse_it_once()
    {
        var w = await Open();
        var deposit = await Deposit(w.Id, 40m);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            factory.Client().PostKeyed($"/v1/transactions/{deposit.Id}/reversal", new { reason = "chargeback" })));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal(0m, await Balance(w.Id));
    }

    [Fact]
    public async Task Statement_shows_running_balance_newest_first_with_paging()
    {
        var w = await Open();
        await Deposit(w.Id, 100m);
        await _api.PostKeyed($"/v1/wallets/{w.Id}/withdrawals", new { amount = 20m, reference = "atm" });
        await Deposit(w.Id, 5m);

        var page1 = await _api.GetFromJsonAsync<StatementDto>($"/v1/wallets/{w.Id}/statement?limit=2");
        Assert.Equal([5m, -20m], page1!.Items.Select(i => i.Amount));
        Assert.Equal([85m, 80m], page1.Items.Select(i => i.BalanceAfter));
        Assert.Equal("atm", page1.Items[1].Reference);
        Assert.NotNull(page1.NextCursor);

        var page2 = await _api.GetFromJsonAsync<StatementDto>($"/v1/wallets/{w.Id}/statement?limit=2&cursor={page1.NextCursor}");
        Assert.Equal([100m], page2!.Items.Select(i => i.BalanceAfter));
        Assert.Null(page2.NextCursor);
    }

    [Fact]
    public async Task Books_always_balance()
    {
        var a = await Open();
        var b = await Open();
        await Deposit(a.Id, 60m);
        await _api.PostKeyed("/v1/transfers", new { sourceWalletId = a.Id, destinationWalletId = b.Id, amount = 15m });
        await _api.PostKeyed($"/v1/wallets/{b.Id}/withdrawals", new { amount = 5m });

        var report = await _api.GetFromJsonAsync<IntegrityDto>("/v1/ledger/integrity");
        Assert.True(report!.Balanced);
        Assert.Equal(0, report.WalletsOutOfSync);
        Assert.Equal(0, report.UnbalancedTransactions);
    }
}