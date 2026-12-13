# Wallet & Ledger API

[![CI](https://github.com/dfw-jnr/wallet-ledger-api/actions/workflows/ci.yml/badge.svg)](https://github.com/dfw-jnr/wallet-ledger-api/actions/workflows/ci.yml)
![.NET](https://img.shields.io/badge/.NET-10_LTS-512bd4)
![PostgreSQL](https://img.shields.io/badge/PostgreSQL-17-336791)
![License](https://img.shields.io/badge/license-MIT-green)

A REST API for customer wallets, built on a **double-entry ledger**. This is the core of any payments,
e-money or iGaming platform. It supports deposits, withdrawals, transfers and reversals. The books
always balance, money can't be spent twice, and retries are safe.

![API docs](docs/api-docs.png)

## What it shows

| Problem | How it is solved |
|---|---|
| Rounding errors | Amounts are stored as `bigint` minor units (cents). An amount with too many decimals for its currency (`1.005 EUR`) is **rejected, never rounded**. JPY (0 decimals) and BHD (3) are handled too. |
| Money appearing or vanishing | Every transaction is a set of entries that **sum to zero**. Deposits and withdrawals post against a per-currency *settlement* wallet, so each currency's balances total exactly 0. `GET /v1/ledger/integrity` proves it. |
| Double spending under load | Wallet rows are locked with `SELECT … FOR UPDATE` inside a transaction before any check. A test fires **25 concurrent withdrawals** at a balance of 100: exactly 10 succeed and the balance ends at 0. A database `CHECK` constraint backs this up. |
| Deadlocks | Locks are always taken in wallet-id order, so opposite transfers A→B and B→A running at the same time can't deadlock. This is tested with 20 parallel transfers. |
| Network retries | Every money movement needs an `Idempotency-Key` header. A retry returns the original result (`200`, `Idempotent-Replayed: true`) and moves no money. The same key with a different body gets `409`. 10 concurrent requests with one key post once. |
| Fixing mistakes | The ledger is append-only. A **reversal** posts opposite entries and links both transactions. It can only happen once, even under concurrent requests (a unique index plus a row lock), and fails if the money has already been spent. |
| Clear errors | Errors use [RFC 9457](https://www.rfc-editor.org/rfc/rfc9457) problem responses with a stable `code` (`insufficient_funds`, `wallet_frozen`, `currency_mismatch`…). |
| Statements | Each entry stores `balanceAfter`, so statements with a running balance are a single indexed query with keyset (cursor) paging. |

Also included: API key auth (constant-time compare), per-key rate limiting, wallet freeze/unfreeze,
health checks, OpenAPI 3.1 with an interactive docs page, and structured logging with source-generated `LoggerMessage`.

## Architecture

```
src/
  WalletLedger.Domain/        Pure C#, no framework: Money, Currency, Wallet, Ledger rules, Result<T>
  WalletLedger.Api/           ASP.NET Core minimal API
    Services/LedgerService    Idempotency → lock wallets → apply domain rules → commit
    Data/                     EF Core 10 + Npgsql, migrations, constraints
    Endpoints/                Routes and request/response contracts
tests/
  WalletLedger.UnitTests/         Ledger rules with no database (fast)
  WalletLedger.IntegrationTests/  Real API + real PostgreSQL in Docker (Testcontainers)
```

Business rule failures are returned as values (`Result<T>`), not exceptions. Only the domain layer can
change a balance, and the API layer only decides what to lock and how to respond.

## Run it

**Docker (API + PostgreSQL):**

```bash
docker compose up --build
```

Open http://localhost:8080/docs, set the `X-Api-Key` header to `dev-key-change-me` and try the endpoints.

**Example:**

```bash
KEY='X-Api-Key: dev-key-change-me'
WALLET=$(curl -s -H "$KEY" -H 'Content-Type: application/json' \
  -d '{"ownerId":"customer-42","currency":"EUR"}' localhost:8080/v1/wallets | jq -r .id)

curl -s -H "$KEY" -H 'Content-Type: application/json' -H 'Idempotency-Key: topup-001' \
  -d '{"amount": 250.00, "reference": "Card top-up"}' localhost:8080/v1/wallets/$WALLET/deposits

curl -s -H "$KEY" localhost:8080/v1/wallets/$WALLET/statement
curl -s -H "$KEY" localhost:8080/v1/ledger/integrity      # {"balanced": true, ...}
```

**Locally:** you need the .NET 10 SDK and a PostgreSQL to point `ConnectionStrings:Ledger` at. Then run `dotnet run --project src/WalletLedger.Api`. In Development the app migrates on startup.

## Endpoints

| Method | Route | |
|---|---|---|
| POST | `/v1/wallets` | Open a wallet (`ownerId`, `currency`) |
| GET | `/v1/wallets?ownerId=` | List a customer's wallets |
| GET | `/v1/wallets/{id}` | Wallet and balance |
| POST | `/v1/wallets/{id}/deposits` | Money in (idempotent) |
| POST | `/v1/wallets/{id}/withdrawals` | Money out (idempotent) |
| POST | `/v1/transfers` | Wallet to wallet, same currency (idempotent) |
| POST | `/v1/transactions/{id}/reversal` | Reverse a transaction (idempotent) |
| GET | `/v1/transactions/{id}` | Transaction with its entries |
| GET | `/v1/wallets/{id}/statement?limit=&cursor=` | Entries with running balance |
| POST | `/v1/wallets/{id}/freeze` · `/unfreeze` | Block or allow movements |
| GET | `/v1/ledger/integrity` | Books balance check |
| GET | `/health` | Liveness and database check |

## Tests

```bash
dotnet test     # needs Docker running for the integration tests
```

There are 34 tests: 18 unit tests for the ledger rules and 16 integration tests against PostgreSQL 17. These cover concurrency, idempotency races, reversals, paging, auth and validation. CI also checks formatting, builds with warnings as errors (latest .NET analyzers), and runs a Docker Compose smoke test.

## License

MIT
