# Developer guide

For developers maintaining BAQU after its move from a .NET 8 Windows service to a .NET 10 one-shot job. This guide
describes the checked-in implementation; it is not proof of production readiness.

Start with the README for [build and test commands](../README.md#build-and-test),
[configuration](../README.md#configuration) and [running locally](../README.md#run-locally). See the
[operator guide](./operator-guide.md) for Azure deployment and support.

## What changed

| Area | Current approach | What this means for maintenance |
|---|---|---|
| Runtime | .NET 10, Linux container on the Defra Alpine parent image. | Deploy a rebuilt image, not files copied to a server. Do not rely on Windows services, the Event Log or a persistent local filesystem. |
| Hosting | One run, then exit. `Program.cs` builds a generic host, runs `IQualityCheckJob` once and returns an exit code. | There is no cron loop, `--force` switch or background service. The schedule belongs to the platform. |
| Configuration | `appsettings.json`, user secrets (Development only) and environment variables. Required settings are validated before anything connects. | Add a setting to the options class, validate it in `Settings.Validate`, and document it in the README table. |
| Data access | EF Core 10 on SQL Server. | The application never creates or migrates a schema. See [Database](#database). |
| People lookup | An HTTPS call to the People API with an Entra ID bearer token. Responses are read into small records (`PersonDto`). | The API key and the `People` database are gone, and there is no Microsoft Graph package. See [People API](#people-api). |
| Concurrency | A SQL application lock on the QC connection. | Take it only at the job's entry point. See [The lock and the save](#the-lock-and-the-save). |
| Watermark | Saved in the same transaction as the quality checks. | A failed save leaves neither. |
| Telemetry | Azure Monitor OpenTelemetry trace exporter, optional, through an explicit user-assigned managed identity. | No developer-credential fallback for telemetry. See [Telemetry](#telemetry). |

## Where to work

Paths are relative to `BAQU`:

| Location | Responsibility |
|---|---|
| `Program.cs` | Argument check, host construction, settings validation, telemetry provider, the single run and its exit code. |
| `Workers/Worker.cs` | `RunOnceAsync`: runs the job, maps the outcome to an exit code (0, 1 or 130), logs it and records the run span. |
| `Workers/WorkerOptions.cs` | The options classes, `Settings.Validate` and `Settings.QcConnectionString`. |
| `Collections/Services.cs` | All service registrations, the two database contexts and the People HTTP client. |
| `Services/QualityCheckJob.cs` | The order of one run: lock, watermark, DAX selection, check creation. |
| `Services/QualityCheckService.cs` | Turns DAX rows into quality checks: vendor parsing, People lookup, names and the progress entry. |
| `Services/DAXService.cs` | Combines updated and expired rows. |
| `Services/ServiceLogService.cs` | Reads the watermark and stages the new progress entry. |
| `Repository/DAXRepository.cs` | The two DAX queries, run concurrently with separate contexts. |
| `Repository/PeopleRepository.cs` | The People API request, route choice and response checks. |
| `Repository/QualityCheckLock.cs` | The application lock and its ownership check. |
| `Repository/QualityCheckDBRepository.cs` | Adds checks and does the single `SaveChanges`. |
| `Data` | `DAXContext` (read only) and `QualityCheckDBContext` (the `Check` / `BankAccount` TPT mapping and `WorkerServiceLog`). |
| `Entities` | EF entities, `ServiceLogs` and the People records in `PersonDto.cs`. |
| `Providers/DateTimeProvider.cs` | The business clock, from `TimeProvider` and `Options:TimeZoneId`. |
| `Telemetry` | `TelemetrySettings` (rules) and `ApplicationTelemetry` (source and exporter). |

Services are registered as scoped, one scope per run, so the QC context and its connection live exactly as long as
the run.

## Startup behaviour

1. The host is built with the JSON console logger, and the command line is not read, so it cannot override configuration. Logging
   for `System.Net.Http.HttpClient` is switched off, because those logs contain request URLs with person identifiers.
   EF Core logs warnings and errors only.
2. `Settings.Validate` checks the time zone, both connection strings (a server and a database must be named), the
   People base URL (absolute HTTPS) and scope (ends in `/.default`). `TelemetrySettings.Resolve` checks the telemetry
   settings. A failure writes one JSON line and exits with code 1 before any connection is made.
3. The run happens in one DI scope. `Worker.RunOnceAsync` returns 0 on success, 130 when cancelled by SIGTERM or
   Ctrl+C, and 1 for any other failure. It logs the exception for failures.
4. The telemetry provider is created before the host and disposed after it, so spans are flushed on every exit path.

## Database

The application owns no schema. The tables exist already and the database team owns them.

- **DAX source:** `RSFDwhVendVendorBankAccountStaging`, read only, mapped by `DAXContext`. The entity maps many
  columns; BAQU uses `VENDACCOUNT`, `MODIFIEDDATETIME`, `MODIFIEDBY`, `EXPIRYDATE` and `BUSINESSNAME`.
- **QC target:** `Check` (the base) and `BankAccount` (the derived type, joined on `CheckId`) are a table-per-type
  mapping. `WorkerServiceLog` holds one row per non-empty run: `LastChange` (the batch's maximum source modification
  date) and `Changes` (the number of checks).
- **Permissions the code needs:** `SELECT` on the DAX table. On QC, `SELECT` and `INSERT` on `Check` and
  `WorkerServiceLog` (EF reads each generated key back, which needs `SELECT` as well as `INSERT`), and `INSERT` on
  `BankAccount`. No DDL.
- **Changing the model:** the mapping must keep matching the deployed tables. `ModelTests` checks the table names, the
  key and the `CheckId` foreign key, and `SqlIntegrationTests` writes through the real mapping. They do not prove the
  deployed schema, because the test databases are created from the model itself.
- **SQL timestamps** are used as stored, with no UTC conversion. Rows are compared with the business local date.

## The lock and the save

- **Why a lock.** A scheduled run and a manual one, or two overlapping runs, would read the same watermark and create
  duplicate quality checks. `QualityCheckLock` takes `sp_getapplock` (resource `BAQU.QualityCheckJob`, exclusive,
  session-owned, zero timeout) on the QC connection and holds it until the scope disposes the context.
- **Connection rules.** The QC connection string is rewritten with `Pooling=false` and `ConnectRetryCount=0`, and the
  QC context has no EF retry strategy. A pooled or silently reconnected session would not hold the lock.
- **Connect retry.** `AcquireAsync` retries up to five times, ten seconds apart, only for transient `SqlException`s (for
  example a database that is resuming). Contention is not retried.
- **Ownership check.** `EnsureHeldAsync` asks `APPLOCK_MODE` just before the save, because EF reopens a dropped
  connection as a new session that does not hold the lock. If the check fails, nothing is written.
- **Atomic save.** The service adds the checks and the progress row to the same context, and
  `QualityCheckDBRepository.SaveQualityChecks` calls `SaveChanges` once, which is one transaction. Do not add a second
  context, a second save or an explicit transaction around it: that would bring back the possibility of a watermark
  without its checks.
- **Take the lock only at the entry point** (`QualityCheckJob`), never inside a repository or service.

## People API

- **Request.** `GET {BaseUrl}/getusers/{route}/{id}` with `Authorization: Bearer <token>`, `X-State` (a fresh value the
  response must echo) and `X-GetManager: true`. The route is `by-samaccount` for `ab123456` or `dt2/ab123456`,
  `by-sid` for `m123456`, `m1234567` or `CX12345`, and `by-mailnickname` for anything else. The identifier is sent as it is,
  as the former service did.
- **Credential.** A singleton `DefaultAzureCredential`, with `PeopleApi:ManagedIdentityClientId` as the managed identity
  client ID when it is set. The token is requested for `PeopleApi:Scope` on every call; the credential caches it.
- **Failures abort the run.** An HTTP error, a token failure, a state mismatch or invalid JSON throws, so no check or
  watermark is written. A successful empty list means "no match" and gives an empty person, and so does a person without a
  display name, as in the former service.
- **Records.** The API returns serialised Microsoft Graph user objects with many properties. BAQU reads the person's
  `surname`, `givenName` and `displayName`, and the manager's `displayName`, `surname` and `givenName`, which arrive under
  `manager.additionalData`. To use another field the API already returns, add a parameter to the record in
  `Entities/PersonDto.cs` and a test. A field the API does not return needs a People API change first. Do not add the
  Microsoft Graph package back for this.
- **Names.** The person name is `"{Surname}, {GivenName}"`, so a missing name gives `", "`. The manager name uses the same
  format only when `displayName`, `surname` and `givenName` are all present, otherwise it is `"Unknown"`.
- **Not verified.** The records follow the shape the API's serializer produces, checked by serialising a Graph user the
  same way. A response from a live People API has not been compared with them.

## Telemetry

Telemetry is off unless `APPLICATIONINSIGHTS_CONNECTION_STRING` (or `ApplicationInsights:ConnectionString`) is set; the
Azure variable wins, and a blank value disables telemetry even when the alternative is set. An optional
`Telemetry:ManagedIdentityClientId` must be a non-empty GUID and requires a connection string, otherwise startup fails, so
a deployment mistake cannot silently disable telemetry.

`Worker.RunOnceAsync` records one `BAQU.Run` span (source `BAQU`, cloud role `BAQU`) with `batch.outcome`, and on failure
`error.type`, never the exception message. `QualityCheckJob` adds `checks.count`. There is deliberately no automatic SQL or
HTTP dependency collection, because People API request URLs contain person identifiers. Add instrumentation only after
agreeing how identifiers are kept out of captured URLs.

## Tests and verification boundaries

- **Run:** see the README. `dotnet test BAQU.sln -c Release --no-build --filter "Category!=SqlIntegration"` runs the unit
  tests, which use fakes and an in-memory HTTP handler. `BAQU.Tests\Test-Sql.ps1` runs the `Category=SqlIntegration` tests
  against a disposable SQL Server container.
- **What the SQL tests cover:** lock contention and release, the checkpoint read after the lock, the commit of the `Check`,
  `BankAccount` and progress rows together, the rollback of all three when the progress insert fails, a reopened
  connection not being accepted as the lock owner, and the DAX query rules.
- **Not covered by tests or verification:** a real Entra token, a live People API, Azure SQL (managed identity login,
  transient errors such as a resuming database), Application Insights ingestion, the deployed table definitions and
  permissions with a least-privilege login for every query, and Azure Container Apps.
- **Keep the suite small.** Test BAQU's own behaviour: row selection, the skip rules, names, the atomic save and the lock.
  Do not add tests for framework or library behaviour, constants, defaults or trivial accessors.
- **Choose the lowest useful layer** for a new test: a service test with fakes before an HTTP or SQL test.

## Compatibility cautions

- **Business date.** The cutoff is the business local midnight from `Options:TimeZoneId`. The former service used the
  server's local date. The zone must be the one whose dates match the SQL timestamps, and `tzdata` must be in the image.
- **First run.** With no `WorkerServiceLog` row the watermark is business midnight minus three days. The table is shared
  with the former service, so the job continues from its last row.
- **Skipped rows.** A row with a blank or non-integer `VENDACCOUNT` is skipped and logged. It does not trigger a People
  lookup. The vendor account is logged; no person identifier is.
- **Failure behaviour.** A People failure now aborts the run, where the former service recorded an empty user for HTTP and
  JSON errors and carried on. That avoids advancing the watermark past rows recorded with wrong names.
- **Routes.** The route patterns and the unescaped identifier are unchanged from the former service, including a SID pattern
  that is only partly anchored (`m123456abc` also matches it). Only the authentication header changed.
- **Reading more than needed.** EF reads every mapped DAX column for each eligible row. Projecting to the five columns in
  use would reduce the data read, but it was not done because it changes existing behaviour.
- **No lock in the former service.** Never run the former Windows service and this job against the same QC database.
- **Parent image defaults.** The Defra production image turns on invariant globalization, and `Microsoft.Data.SqlClient` does
  not support it. The Dockerfile sets `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false` and installs ICU; keep both. The
  `.dockerignore` is deny-by-default, so a new source folder must be added to it, and the image build is the only check
  that catches a missing entry.
- **Test tooling.** The tests use xUnit v2 with the VSTest adapter, as the build pipeline expects.
