# Tally architecture

Tally is one ASP.NET Core process with two front ends. The Razor Pages UI is rendered by the server and calls the application services directly. The React client in `web/` is a separate static app that reaches the same services only through the JSON API. Both paths end in the domain model, which owns every rule about what a claim may do.

```mermaid
flowchart LR
    subgraph Browser
        RP[Razor Pages UI<br/>cookie + antiforgery]
        SPA[React client<br/>web/src, typed ApiClient<br/>token in memory]
    end

    subgraph Edge["nginx (containers) or Vite dev server"]
        PX[static files<br/>/api proxy]
    end

    subgraph App["Tally.Web (ASP.NET Core, .NET 10)"]
        PAGES[Pages/*<br/>cookie scheme]
        API[Api/ClaimEndpoints<br/>Api/AuthEndpoints<br/>JWT bearer only]
        ERR[ErrorResults<br/>Error to RFC 9457]
        SVC[Application<br/>ClaimService, AuthService]
        DB[Infrastructure/Data<br/>TallyDbContext<br/>Sqlite / Postgres subclasses]
    end

    DOM[Tally.Domain<br/>ExpenseClaim, Money, Result, Error<br/>no dependencies]
    STORE[(SQLite or PostgreSQL<br/>claims, users,<br/>data protection keys)]

    RP --> PAGES
    SPA --> PX --> API
    PAGES --> SVC
    API --> SVC
    API --> ERR
    SVC --> DOM
    SVC --> DB --> STORE
```

## Decision records

### 1. Business rules return errors as values

Context. A claim has a small state machine (submitted, approved, rejected, withdrawn) with rules about who may move it: nobody reviews their own claim, only pending claims change, submissions older than the allowed window are refused.

Decision. Every transition is a method on `ExpenseClaim` that returns a `Result` carrying an `Error` with a stable code and a kind. `ErrorResults.ToProblem` maps the kind to an HTTP status in one place and puts the code in the problem details.

Consequences. All transitions are unit tested without a database or HTTP. Clients branch on codes such as `claim.concurrent_update` rather than message text, which the React client does. The cost is a little more ceremony at each call site than throwing would need.

### 2. Optimistic concurrency on claims

Context. Two approvers can open the same pending claim and act on it at nearly the same time. Last write wins would silently overwrite one decision.

Decision. Each claim carries a `Version` that changes on every transition and is configured as an EF Core concurrency token. A losing save becomes `claim.concurrent_update`, returned as 409.

Consequences. No locks are held while a reviewer reads. The losing reviewer sees a clear message and a refreshed list. An integration test forces the race through the service on SQLite and, in CI, on Postgres, and checks the losing review gets `claim.concurrent_update`. The mapping from that error to 409 is shared by every endpoint and is not tested separately for this case.

### 3. One model, a migration history per database

Context. SQLite keeps local work and tests fast; anything shared should run on Postgres. The two need different migrations.

Decision. Services depend on an abstract `TallyDbContext`. `SqliteTallyDbContext` and `PostgresTallyDbContext` are empty subclasses that each own their migrations, and configuration picks one. Money is stored as integer minor units so sums match on both, since SQLite has no real decimal type.

Consequences. The integration suite runs unchanged against either database. Adding a migration means generating it twice, once per provider.

### 4. The React client is a separate app on the public API

Context. The API and its OpenAPI document existed for clients other than the server-rendered pages, but nothing exercised them the way an independent front end would.

Decision. `web/` is a Vite, React and TypeScript app that uses only `/api` endpoints through a hand-written typed client. In development Vite proxies `/api`; in containers nginx serves the build and proxies `/api`, so the browser always sees one origin and the API needs no CORS policy. The bearer token and refresh token stay in memory, not in browser storage.

Consequences. The client has its own lint, type check, tests and CI job, but its tests run against a fake `fetch`, so nothing in CI catches drift between the client and the real API. The response types in `web/src/api/types.ts` are kept in step with `Application/Contracts.cs` by hand. Generating them from `/openapi/v1.json`, or a smoke test of the built client against the API container, is the next step if the API grows. Reloading the page signs the user out.

### 5. OpenTelemetry, off by default

Context. Logs say what happened to one claim, but not where a slow request spent its time or how long reviews take across the team. The app should be observable with the usual tools without forcing anyone who clones it to run a collector.

Decision. The app uses the OpenTelemetry SDK with the ASP.NET Core and EF Core instrumentation libraries, plus its own `Tally` trace source and meter for the claim use cases and business metrics. `Telemetry:Exporter` chooses `None`, `Console` or `Otlp`, and defaults to `None`. Domain error codes go on spans as `error.type` and `tally.error.code`, the same codes the API returns.

Consequences. Request, use case and SQL spans line up in one trace, and the problem details `traceId` leads straight to it. The EF Core instrumentation package is still a beta, because the database semantic conventions it follows aren't stable yet, so its attribute names may change on upgrade. SQL text is recorded with placeholders and parameter values are left out. Spans are created even when nothing exports them, a small cost accepted so tests and the default setup run the same code.
