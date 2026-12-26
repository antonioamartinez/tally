# Tally

Tally is a small expense claims system for teams. An employee submits an expense, someone with the approver role approves or rejects it, and approved spend can be totalled by category and converted into one base currency. The hard parts are the ones real approval workflows get wrong: two reviewers acting on the same claim at once, people approving their own spend, money that drifts through floating point, and a browser session being used to call the API on someone's behalf.

The core is an ASP.NET Core service on .NET 10 with EF Core 10, running on SQLite locally and PostgreSQL anywhere shared. It exposes a JSON API with an OpenAPI document and serves a Razor Pages UI from the same application services. A separate React and TypeScript client in `web/` talks to the API only, through a typed client, the way a mobile app or another team's front end would.

## Design in brief

Business rules live in a domain project with no dependencies. A claim changes state only through methods on the aggregate, and those return a `Result` with a stable error code instead of throwing, so every failure has a name (`claim.self_review`, `claim.concurrent_update`) that the API turns into RFC 9457 problem details and that clients branch on. Concurrent reviews are caught with an optimistic concurrency token and come back as a 409. Money is an integer count of minor units. Pages use cookies and the API accepts only bearer tokens, so the two can't be crossed.

The trade-offs are deliberate. Three projects instead of a full Clean Architecture template, because the boundary that matters (rules can't reach for a database or HTTP context) is enforced by project references and more layers would add ceremony without protecting anything. Local password auth instead of ASP.NET Core Identity, because two roles don't need its tables; a real deployment would take tokens from an identity provider. A hand-written TypeScript API client instead of a generated one, because the nine calls it makes are easier to review by hand than generated code. [docs/architecture.md](docs/architecture.md) has the component diagram and the decision records, and the longer notes are further down.

## How it is tested

`dotnet test` runs 44 unit tests on the domain rules and 92 integration tests that start the real app in memory with `WebApplicationFactory` and talk to it over HTTP against a real database. By default that is in-memory SQLite. CI runs the integration suite a second time against a Postgres service container, because EF Core's in-memory provider has no constraints or concurrency tokens and would hide exactly the bugs worth catching. One of them, a sign-out landing while a refresh is in flight, runs only on Postgres, because SQLite lets one writer in at a time and the race can't happen there. One integration test makes a second reviewer act on a stale read after the first has approved, and checks that the service returns `claim.concurrent_update` (the API maps it to 409) and the first decision stands. Another walks every endpoint the app maps, API routes and Razor Pages alike, sends each one an anonymous request and fails if anything outside a short public list (sign-in, registration, refresh, sign-out, `/health`, the OpenAPI document, the home page and the account pages) answers instead of refusing, so a new endpoint can't ship without authorization.

The web client has its own checks: ESLint with type-aware rules, Prettier, a strict TypeScript compile and Vitest tests that drive the screens through React Testing Library against a fake `fetch`, including the concurrent-review error path. An accessibility test runs axe-core over the sign-in screen, an employee's claims and the review queue and fails on any violation it can detect without a browser layout (labels, accessible names, roles, table structure; colour contrast needs a real browser and isn't checked).

CI fails the build on a failing test on either database, on any compiler warning (warnings are errors), on a lint, format or type error in the client, on either Docker image failing to build, on a known vulnerable package (NuGet audit runs on every restore and the build treats its warnings as errors; `npm audit --audit-level=high` for the client), on the smoke test or restore check below, and on a format, validation or TFLint error in the Terraform or an invalid collector config.

## Running it

You need the .NET 10 SDK, and Node 22 for the React client.

```bash
dotnet run --project src/Tally.Web
```

The Development profile creates a SQLite file, applies migrations and seeds two demo users. Open http://localhost:5080 for the Razor Pages UI and http://localhost:5080/scalar for interactive API docs. Both demo accounts use the password `tally-demo-password`:

- `employee@tally.local` submits claims
- `approver@tally.local` reviews them

For the React client, with the API running:

```bash
cd web
npm ci
npm run dev
```

It is on http://localhost:5173 and proxies `/api` to port 5080, so the browser sees one origin and the API needs no CORS policy. `npm test`, `npm run lint` and `npm run typecheck` run its checks.

To run everything on Postgres in containers instead:

```bash
docker compose up --build
```

The Razor Pages UI and API are on http://localhost:8080 and the React client on http://localhost:3000, served by nginx, which proxies `/api` to the app. The demo users are the same. The compose file is for a laptop; its passwords and signing key are placeholders.

CI then starts that compose stack and runs two scripts against it, which you can run the same way (they need curl and jq):

```bash
docker compose up -d --build
scripts/smoke-test.sh            # health, both UIs, sign-in, submit and list a claim through nginx
scripts/backup-restore-check.sh  # stop the app, pg_dump the database, restore it into a new one, compare row counts
docker compose down -v
```

The restore check proves a `pg_dump` backup of this schema restores cleanly. It doesn't exercise Azure's own backups; [infra/azure/README.md](infra/azure/README.md) covers those and how to roll back a bad deploy.

To run the integration tests against your own Postgres server, which creates and drops a throwaway database:

```bash
TALLY_TEST_POSTGRES="Host=localhost;Username=postgres;Password=postgres" \
  dotnet test --project tests/Tally.IntegrationTests
```

## Deploying to Azure

`infra/azure` is a Terraform configuration that runs the app on Azure Container Apps, with PostgreSQL Flexible Server on a private network, the image in a container registry pulled with a managed identity, and an OpenTelemetry Collector sidecar sending traces, metrics and logs to Application Insights. CI checks it with `terraform fmt`, `terraform validate`, TFLint and the collector's own config check, none of which need Azure credentials; nothing applies it automatically. [infra/azure/README.md](infra/azure/README.md) has the steps, what it costs and the known gaps, including that the React client isn't deployed yet.

## Using the API

```bash
TOKEN=$(curl -s -X POST localhost:5080/api/auth/token \
  -H 'content-type: application/json' \
  -d '{"email":"employee@tally.local","password":"tally-demo-password"}' | jq -r .accessToken)

curl -s -X POST localhost:5080/api/claims \
  -H "authorization: Bearer $TOKEN" -H 'content-type: application/json' \
  -d '{"description":"Taxi to the airport","category":"Travel","amount":38.50,"currency":"USD","incurredOn":"2026-11-18"}'
```

| Method | Path | Who |
| --- | --- | --- |
| POST | `/api/auth/register`, `/api/auth/token`, `/api/auth/refresh`, `/api/auth/sign-out` | anyone |
| GET | `/api/auth/me` | signed in |
| GET, POST | `/api/claims` | signed in, own claims |
| GET | `/api/claims/{id}` | owner or approver |
| POST | `/api/claims/{id}/receipt` | owner, while the claim is pending |
| GET | `/api/claims/{id}/receipt` | owner or approver |
| POST | `/api/claims/{id}/withdraw` | owner |
| POST | `/api/claims/{id}/approve`, `/reject` | approver, not on their own claim |
| GET | `/api/reviews` | approver |
| GET | `/api/reports/approved-totals?from=&to=` | approver |
| GET | `/api/exchange-rates` | approver |
| PUT | `/api/exchange-rates/{currency}` | approver |
| GET | `/api/audit?entityType=&entityId=` | approver |
| GET | `/health`, `/openapi/v1.json` | anyone |

Errors come back as RFC 9457 problem details with a stable `code` field, such as `claim.self_review` or `claim.invalid_transition`, so a client can branch on the code instead of parsing the message. Errors the framework produces under `/api` (an unknown route, the wrong method, a missing token, a rate limit, an unhandled exception) come back as problem details too, with the status and `traceId` but no `code`. Outside Development a 500 never includes the exception's message or stack trace.

## Tracing and metrics

The app is instrumented with OpenTelemetry. Telemetry leaves the process only when you ask it to, so a plain `dotnet run` or `docker compose up` needs no collector.

**Traces.** Every HTTP request gets a server span from the ASP.NET Core instrumentation, except `/health` and paths under it, which load balancers poll often enough to drown everything else. Health checks are still counted in the HTTP metrics. Every SQL command EF Core sends gets a client span from the EF Core instrumentation, with the statement text and placeholders in place of parameter values. Between the two, `ClaimService` adds one span per write use case on the `Tally` source: `claim.submit`, `claim.approve`, `claim.reject` and `claim.withdraw`. A transition span carries the claim id from the start and the outcome once it succeeds; a successful submit carries the new claim's id and category. When a rule refuses the change, the span is marked as an error and tagged with the same stable code the API returns, such as `claim.self_review` or `claim.concurrent_update`. An unexpected exception marks the span as an error too and is attached to it as an exception event. The `traceId` field in every problem details response is the request's W3C trace context (`00-<trace id>-<span id>-<flags>`), so the 32 characters after `00-` are the trace id to search for.

**Metrics.** The `Tally` meter records four instruments:

| Name | Type | Attributes |
| --- | --- | --- |
| `tally.claims.submitted` | counter | `tally.claim.category` |
| `tally.claims.decided` | counter | `tally.claim.outcome`: approved, rejected or withdrawn |
| `tally.claims.concurrent_updates` | counter | `tally.claim.operation`, such as `claim.reject` |
| `tally.claims.review.duration` | histogram, seconds from submission to approval or rejection | `tally.claim.outcome` |

The review histogram uses buckets from one minute to 30 days, since the default buckets are tuned for milliseconds. Withdrawals aren't reviews and stay out of it. ASP.NET Core's built-in meters are collected too, including `http.server.request.duration`, Kestrel connections, rate limiting, authentication and authorization.

**Exporters.** `Telemetry:Exporter` picks where spans, metrics and logs go:

- `None` (the default) exports nothing.
- `Console` writes spans as they finish and metrics every 10 seconds to standard output.
- `Otlp` sends spans, metrics and logs over OTLP to the endpoint in `OTEL_EXPORTER_OTLP_ENDPOINT` (gRPC on `http://localhost:4317` if unset). The other standard `OTEL_EXPORTER_OTLP_*` variables apply as well.

```bash
Telemetry__Exporter=Console dotnet run --project src/Tally.Web
```

To browse traces and metrics in a UI, `compose.observability.yaml` adds the standalone .NET Aspire dashboard to the compose stack and points the app at it:

```bash
docker compose -f compose.yaml -f compose.observability.yaml up --build
```

The dashboard is on http://localhost:18888, from the `mcr.microsoft.com/dotnet/aspire-dashboard:13.6.5` image. It runs with anonymous access and keeps telemetry in memory only, so it is for a laptop, like the rest of the compose file.

To keep telemetry somewhere that lasts, `compose.grafana.yaml` sends it to Grafana Cloud, whose free tier keeps traces, metrics and logs for 14 days. [docs/grafana-cloud.md](docs/grafana-cloud.md) covers the account, the token and where to look.

The packages are the OpenTelemetry SDK's hosting, ASP.NET Core instrumentation, console and OTLP exporter packages, plus `OpenTelemetry.Instrumentation.EntityFrameworkCore`, which is still a prerelease because the database semantic conventions it follows aren't stable, so its attribute names may change on upgrade. The tests also use `OpenTelemetry.Exporter.InMemory`.

The integration tests check the wiring with OpenTelemetry's in-memory exporter: that an approval produces a server span, a `claim.approve` span under it and the database spans under that, with SQL text but not the review note's value, that a refused approval carries its error code on the span and its trace id in the response, that health checks produce no spans, and that the workflow updates each business metric.

## Design decisions

The longer version of the choices above, and the reasons behind them.

**Three projects, not a full Clean Architecture template.** `Tally.Domain` has the entities and rules and depends on nothing. `Tally.Web` holds the API endpoints, Razor Pages, application services and EF Core. Splitting Web into Application, Infrastructure and Api projects would add ceremony without protecting anything at this size; the boundary that matters is that business rules can't reach for a database or an HTTP context, and the domain project enforces that by having no references. If a second host appeared (a worker processing receipts, say) the services and data folders would move into their own project at that point.

**The rules live in the aggregate, and failures are values.** A claim only changes state through `Submit`, `Approve`, `Reject` and `Withdraw` on `ExpenseClaim`. Those methods return a `Result` carrying an `Error` with a code and a kind (validation, forbidden, conflict and so on) instead of throwing. Exceptions are kept for things that are actually exceptional. The API maps error kinds to status codes in one place, and the unit tests can cover every transition without a database. Request DTOs also carry data annotations, checked by the validation built into .NET 10 minimal APIs, so callers get field-level 400s early. That duplicates a few checks on purpose: the annotations shape the request, the domain decides what is allowed.

**Money is stored as an integer count of minor units.** 12.34 USD is stored as 1234 with the currency code beside it. That avoids floating point drift, rejects amounts with too many decimal places for the currency (JPY has none), and sums identically on SQLite, which has no real decimal type, and on Postgres. The single-claim cap lives there too, as a count of minor units, so the API has no second limit in dollars that would wrongly reject 150,000 JPY. Claims keep the currency they were made in. For reports, an `ExchangeRates` table holds how many units of the base currency (`Reporting:BaseCurrency`, USD by default) one unit of each supported currency is worth. The approved totals report still sums per category and currency in SQL, then converts each row at the current rate and returns it as `baseTotal` beside the original `total`, rounded half away from zero to the base currency's minor unit, so rows in different currencies can be added up. The table is seeded by migration with rough USD rates that are placeholders, not market rates. Approvers set real ones with `PUT /api/exchange-rates/{currency}`, which records who set each rate and when, and against which base currency; the base currency's own rate is fixed at 1. There is no rate feed and no rate history, so a report always uses today's rate, even for spend from last quarter. Each rate row stores the base currency it is in, USD for the seeded rows. A report uses a rate only when that base matches `Reporting:BaseCurrency`, so after the base currency changes, a report that needs a rate still in the old base answers 409 with `report.rate_missing` instead of converting into the wrong currency, until an approver sets that rate again.

**Two approvers can't both act on the same claim.** Each claim has a version that changes on every transition and is configured as an EF Core concurrency token. If two reviewers load the same pending claim and both act, the second save fails and the API returns 409 with `claim.concurrent_update`. An integration test forces this race through the service and checks the losing review gets `claim.concurrent_update`.

**Cookies for pages, bearer tokens for the API, never crossed.** The Razor Pages use a cookie (HttpOnly, SameSite Strict, antiforgery tokens on every form). Everything under `/api` requires a policy that only accepts JWT bearer tokens, so a browser that happens to hold a session cookie can't be tricked into calling the API. Passwords are hashed with ASP.NET Core's `PasswordHasher` (PBKDF2) and tokens are signed with HMAC-SHA256. An access token lasts 15 minutes (`Jwt:Lifetime`) and comes with a refresh token that lasts 7 days (`Jwt:RefreshTokenLifetime`). `POST /api/auth/refresh` takes the refresh token and returns a new access token and a new refresh token; the old refresh token is then used up. The database keeps only a SHA-256 hash of each refresh token. Every refresh token belongs to the family started by one sign-in, and presenting a used one a second time means someone else holds a copy, so the app revokes every token in that family and answers `auth.refresh_token_reused`. The holder has to sign in again, and so does whoever copied the token. A token is used up by a single conditional update, so two requests racing with the same token can't both succeed. Other sign-ins of the same user are not affected. `POST /api/auth/sign-out` takes a refresh token and revokes every token in its family, so that sign-in can't be refreshed again. It answers 204 whether or not the token was known, so it can't be used to check whether a token exists. Access tokens already issued keep working until they expire (`Jwt:Lifetime`, 15 minutes by default), because nothing checks them against the database. A background service deletes expired and revoked rows when the app starts and then once an hour. Used rows stay until they expire, because a used row is what catches a copied token being presented again; deleting an expired or revoked row changes nothing a client sees, since both already answer `auth.invalid_refresh_token`. Every instance runs the cleanup, which is harmless because it is one delete statement. The full ASP.NET Core Identity stack isn't used because two roles and a password don't need its tables and UI; in a real company the app would accept tokens from an identity provider such as Entra ID or Auth0 and drop local passwords entirely. Self-registration only ever creates employees and answers the same way whether or not the email was already taken, so it can't be used to find out who has an account. Registration, the token endpoint and the login page share one rate limit per client address (`RateLimiting:LoginPermitsPerMinute`, 10 a minute). `POST /api/auth/refresh` and `POST /api/auth/sign-out` share a separate, higher limit per client address (`RateLimiting:RefreshPermitsPerMinute`, 120 a minute), so offices behind one address can keep refreshing 15-minute tokens and refreshes don't use up the sign-in budget. Behind a reverse proxy that address comes from X-Forwarded-For, and whether the browser used HTTPS comes from X-Forwarded-Proto, so the sign-in cookie is marked Secure and HSTS is sent when it did. Both headers are believed only from the proxies listed in `ReverseProxy:KnownProxies` or inside the address ranges in `ReverseProxy:KnownNetworks` (plus loopback, the framework default), so one busy client can't lock everyone out and a direct caller can't invent a new address to dodge the limit or claim HTTPS. That protection holds only while those entries cover nothing but the proxy; a wide range, as the Azure setup uses, relies on the proxy being the only way in. Ranges are written as network addresses, for example `10.0.0.0/24`. TLS is expected to end at a load balancer or reverse proxy that redirects plain HTTP itself, so the app doesn't redirect by default. For a setup where nothing in front does, `HttpsRedirection:Enabled` turns on ASP.NET Core's HTTPS redirection (307 to the same path), with `HttpsRedirection:HttpsPort` naming the port when the app can't work it out from its own bindings. A request a trusted proxy marks as HTTPS isn't redirected, and `/health` is never redirected so plain-HTTP health probes keep working. `/api` isn't redirected either: with the switch on, a plain-HTTP API request gets 400 with `api.https_required`, because a client that sent a password or bearer token over plain HTTP has already exposed it, and a redirect would only have it send the secret again. HSTS doesn't depend on the switch: outside Development it is sent on every response to a request that arrived over HTTPS, directly or through a trusted proxy, except to localhost.

**Provider-neutral data access with a migration history per provider.** Services depend on an abstract `TallyDbContext`. `SqliteTallyDbContext` and `PostgresTallyDbContext` are empty subclasses that exist so each provider keeps its own migrations, which is one of the two approaches the EF Core docs describe for targeting more than one database with one model. Configuration picks the provider. Migrations can be applied at startup for local runs and demos; in production they would run as a deploy step (an EF migration bundle), so the running app needs no rights to change the schema and a failed migration fails the deploy rather than the app's startup. EF Core takes a lock while migrating, so instances starting together don't corrupt the schema either way.

**Receipts go through a storage interface.** `POST /api/claims/{id}/receipt` takes one file as the multipart form field `file`. A claim has at most one receipt, attached by its submitter while the claim is pending. The rules are on `Receipt` in the domain project: at most 5 MB, PDF, PNG or JPEG only, and the file's first bytes must match the type the client declared, so a script uploaded as `image/png` is refused. The file goes to an `IReceiptStore` under a key the app makes (`claims/{claim id}/{receipt id}`), and a row in `Receipts` records its name, type, size, uploader and key; a unique index on the claim settles two uploads racing for the same claim, and the loser's file is deleted. The insert also checks the claim's version, so a claim approved, rejected or withdrawn while the file was being stored gets no receipt and the upload answers 409 with `claim.concurrent_update`. If the copy or the save fails for any other reason, including the client going away or the disk filling up part way through the copy, the stored or partly stored file is deleted and the error is passed on rather than reported as a duplicate. A delete that fails during that cleanup is logged and doesn't replace the original error. Downloads are sent as attachments with `X-Content-Type-Options: nosniff`. `Receipts:Store` picks the store. `LocalDisk`, the default, writes files under `Receipts:LocalPath` (`App_Data/receipts` under the content root, `/data/receipts` in the Docker image). `AzureBlob` writes blobs to the container named in `Receipts:AzureBlobContainer` using the connection string in `Receipts:AzureBlobConnectionString`; the container must already exist. The Azure adapter is tested only against an in-memory stand-in for the container, and the Terraform doesn't create a storage account yet, so the deployed app would keep receipts on the container's own disk and lose them on redeploy. The upload endpoint skips antiforgery checks because the API accepts only bearer tokens, which a browser never attaches by itself. Claim responses don't say whether a receipt is attached yet; a client finds out by asking for it.

**An audit trail is written in the same transaction as the change.** A SaveChanges interceptor, `AuditInterceptor`, looks at every user and claim the call is about to create, update or delete and adds an `AuditEntries` row for each, holding the entity type and id, the action, the signed-in user taken from the request's `sub` claim, the time and a JSON object of each changed property's old and new value. Because the rows go out in the same SaveChanges call, a change that fails, such as a review that loses the concurrency race, leaves no entry, and one that is saved always has one. Password hashes are recorded as `(redacted)`, and a claim's `Version` token is left out. Self-registration, startup seeding and anything else with no signed-in user is recorded with no actor. Approvers read the trail newest first from `GET /api/audit`, filtered by `entityType` (`ExpenseClaim` or `User`) and `entityId`. Rows are never updated or deleted by the app, though nothing in the database stops someone with write access to the table from doing so.

**State that has to outlive a container lives in the database.** ASP.NET Core signs cookies and antiforgery tokens with data protection keys, which by default sit in the container's file system and vanish on redeploy, signing everyone out. Here they are stored in the database, so a container restart doesn't sign anyone out and more than one instance can share the keys. Set `DataProtection:Certificate:Path` to a PKCS#12 (.pfx) file, and `DataProtection:Certificate:Password` to its password, and each key is encrypted with that certificate before it is written, then decrypted with the same certificate when an instance loads the key ring, so the certificate doesn't need to be in the machine's certificate store. The app refuses to start if the file can't be read or holds no private key. Without a path, as in local development and the compose file, keys are stored unencrypted as before and ASP.NET Core logs a warning saying so. An instance started without the certificate can't use keys written with it. Rotating to a new certificate isn't handled yet: keys written under the old one need it to decrypt them, so the old certificate has to stay available until those keys expire.

**Testing against real databases, not mocks.** EF Core's in-memory provider doesn't behave like a relational database (no constraints, no concurrency tokens, different query translation), so the integration tests use real SQLite and, in CI, real Postgres. The test doubles are `FakeTimeProvider`, used by the unit tests for the 90-day submission window and by integration tests that let refresh tokens expire and run the token cleanup, an in-memory stand-in for an Azure blob container, used to test the Azure receipt store without Azure, and an in-memory receipt store plus a save interceptor that fails on purpose, used to check that a failed or cancelled upload leaves no file behind and that a losing upload in a race gets `receipt.already_attached`. A stream that breaks off part way through checks that the local-disk store is left with no partial file. Time comes from `TimeProvider` everywhere, never `DateTime.Now`.

**Razor Pages for the built-in UI, and a separate React client on the API.** The server-rendered UI is four pages of forms and tables. It needs no JavaScript build and calls the same `ClaimService` as the API, so the two can't drift. The React client in `web/` exists to prove the API stands on its own: it uses nothing but the public endpoints, keeps its bearer token and refresh token in memory rather than browser storage (a reload signs you out, which is the price), swaps an expired access token for a new one with the refresh token, with requests that fail at the same moment sharing one refresh because each refresh token works once, signs out only when the refresh itself gets a 401 (a rate limit, server error or network failure fails that request and keeps the session), revokes that sign-in's refresh tokens on the server when you press Sign out, and maps the API's error codes to messages, such as telling an approver that someone else acted on a claim first.

**Smaller choices.** Central package management keeps versions in one file. Warnings fail the build. Logging uses `[LoggerMessage]` source-generated methods, and outside Development it writes one JSON object per line for a log pipeline. IDs are UUID version 7, which sort by creation time and index well. The Docker image restores in its own layer and runs as the non-root user the .NET images provide.

## Next steps

- Hold the data protection certificate in a cloud key vault instead of a .pfx file the app reads from disk. The Azure setup supplies no certificate yet, so keys there are still stored unencrypted.
- Hand authentication to an identity provider such as Entra ID or Auth0 and drop local passwords.
- Load exchange rates from a feed and keep their history, so a report can convert at the rate on the day of the expense.

On the first start against an empty database EF Core logs one error while checking for its migrations history table. That is EF's normal behaviour before the table exists, not a failure.

## Layout

```
src/
  Tally.Domain/            entities (claims, users, receipts, exchange rates), value objects, Result and Error; no dependencies
  Tally.Web/
    Api/                   minimal API endpoints and problem-details mapping
    Application/           ClaimService, AuthService, TokenService, ExchangeRateService, ReceiptService, AuditService, request and response types
    Infrastructure/Auth/   cookie and JWT setup, token issuing, refresh token entity and cleanup, policies
    Infrastructure/Data/   DbContext, provider subclasses, migrations, startup migration and seeding, audit interceptor
    Infrastructure/Storage/  receipt storage interface, local disk and Azure Blob adapters
    Infrastructure/Telemetry/  OpenTelemetry setup, the Tally trace source and business metrics
    Pages/                 Razor Pages UI
tests/
  Tally.UnitTests/         domain rules
  Tally.IntegrationTests/  the app over HTTP against SQLite or Postgres
web/
  src/api/                 typed API client and the response types it returns
  src/auth/                in-memory session, bearer token and refresh token
  src/screens/             sign-in, my claims, review queue
  nginx/                   container config: static files plus the /api proxy
scripts/                   smoke test and backup restore check for the compose stack
infra/
  azure/                   Terraform for Azure Container Apps, PostgreSQL and Application Insights
docs/
  architecture.md          component diagram and decision records
```
