# BAQU

BAQU (Bank Account Quality Updates) creates quality-check records for vendor bank
accounts that changed in DAX. Each run reads the accounts modified since the last
run, looks up who modified them in the People API, and writes one quality check per
account to the shared QC database. It is a .NET 10 console application that runs once
and exits, as a Linux container job (for example an Azure Container Apps Job) or
directly from the command line. It has no UI, HTTP listener or internal schedule.

**Azure deployment and live integrations have not been verified.** No live SQL
Server, People API, Entra ID or Azure Monitor resource has been contacted.

For maintenance and handover, see the [developer guide](./docs/developer-guide.md) and
the [operator guide](./docs/operator-guide.md).

The solution is `BAQU.sln`:

| Project | Purpose |
|---|---|
| `BAQU` | The job. |
| `BAQU.Tests` | xUnit tests. `Category=SqlIntegration` tests run against a disposable SQL Server container. |

## Build and test

Run from the repository root in PowerShell with the .NET 10 SDK:

```powershell
dotnet restore BAQU.sln
dotnet build BAQU.sln -c Release --no-restore
dotnet test BAQU.sln -c Release --no-build --filter "Category!=SqlIntegration"
& .\BAQU.Tests\Test-Sql.ps1
```

The unit tests use fakes and need no SQL Server, Entra or Azure. `Test-Sql.ps1` runs
the SQL integration tests. It needs Docker (Linux containers) and an **already
cached** `mcr.microsoft.com/mssql/server:2022-CU20-ubuntu-22.04` image. It starts a
uniquely named container on a random loopback-only port with a random password, runs
the tests against uniquely named synthetic databases, and removes its own container
afterwards. It never pulls images or touches other containers. The tests refuse to
run against anything but that helper, so do not point them at an existing database.

## Configuration

Settings come from `appsettings.json`, `appsettings.{Environment}.json`, user secrets
(Development only) and environment variables, in that order; later sources win.
Environment variables use `__` as the section separator. The checked-in JSON contains
no environment facts or credentials. Command-line configuration overrides are not
supported. Startup validates the required settings before connecting, and a missing
or invalid one stops the job with exit code 1 and a clear message.

| Setting (environment variable spelling) | Requirement |
|---|---|
| `ConnectionStrings__DAX` | Required. DAX server and database, including authentication. |
| `ConnectionStrings__QC` | Required. The shared QC server and database, including authentication. All instances must use the same database, because the run lock lives there. |
| `Options__TimeZoneId` | Required. The business time zone, for example `Europe/London`, whose local dates match the SQL timestamps. |
| `Options__ExcludeList__0`, `__1`, … | Optional. Modifiers whose changes are ignored. |
| `PeopleApi__BaseUrl` | Required. Absolute HTTPS base URL of the People API. |
| `PeopleApi__Scope` | Required. The People API application ID URI scope, `api://<people-api-client-id>/.default`. |
| `PeopleApi__ManagedIdentityClientId` | Optional. Client ID (GUID) of a user-assigned managed identity; blank uses the system-assigned identity. |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | Optional. Telemetry is off unless it is set. `ApplicationInsights__ConnectionString` is the alternative, used only when the former is absent; a blank former disables telemetry. |
| `Telemetry__ManagedIdentityClientId` | Optional. Client ID (GUID) of the user-assigned managed identity that authenticates ingestion. It needs a connection string, and a blank or invalid value fails startup. Required when local authentication is disabled on the Application Insights resource; the identity needs **Monitoring Metrics Publisher**. |

Use managed identity where supported, and supply any retained secret through an
external secret store (for example Key Vault with RBAC), never in source or image
layers. SQL authentication is the operator's and DBA's choice through the SqlClient
connection string.

The People API token comes from a singleton `DefaultAzureCredential`, which caches
and refreshes it. In Azure it uses the managed identity; locally it falls back to
developer credentials such as Azure CLI sign-in. The People API read app role
(`People.Read` by default) must be assigned to the BAQU identity.

The application never creates or migrates the database schema.

## How a run works

1. **Lock.** The job takes a SQL application lock (`sp_getapplock`, resource
   `BAQU.QualityCheckJob`, exclusive, session-owned) on the QC connection. If another
   run holds it, the job fails immediately; contention is never an empty success.
   Connecting and locking is retried up to five times, ten seconds apart, for
   transient SQL errors only (for example a database that is resuming).
2. **Watermark.** The latest `LastChange` in `WorkerServiceLog`; with no rows, business
   local midnight minus three days.
3. **Selection.** DAX rows with `modified > watermark` and `modified < business local
   midnight`, excluding the configured modifiers, read by two concurrent queries.
   Expiry `1900-01-01` means updated and any other date, including a future one, means
   expired. Expired rows are dropped when an updated row has the same vendor string.
   SQL timestamps are used as stored, without UTC conversion.
4. **Checks.** Rows with a blank or non-integer vendor account are skipped. For each
   remaining row the modifier is looked up in the People API and one check is created:
   type 3, not archived, vendor account as the FRN, the business name, the source
   modification date, and the names. The person name is `"Surname, GivenName"` and the
   manager name uses the same format when the API returns the manager's `displayName`,
   `surname` and `givenName`; otherwise it is `"Unknown"`.
5. **Save.** The checks and one `WorkerServiceLog` row (the batch's maximum
   modification date and the number of checks) are saved by a single `SaveChanges`, so
   they commit together. Immediately before it, the lock is verified with
   `APPLOCK_MODE`; a connection that EF reopened as a new session does not hold the
   lock, so nothing is written. An empty or all-invalid batch writes nothing.

The QC connection therefore has pooling and SqlClient reconnection disabled and no EF
retry strategy. DAX queries retry independently. The lock is released when the job's
scope disposes the QC connection.

### People API

Requests use `Authorization: Bearer <token>`, `X-State` (the response must echo it) and
`X-GetManager: true`. The route follows the identifier: SAM account names (`ab123456`
or `dt2/ab123456`) use `by-samaccount`, SIDs (`m123456`, `CX12345`) use `by-sid`, and
anything else uses `by-mailnickname`. A successful empty list, or a user without a
display name, gives an empty person. HTTP errors (including 401 and 403), token
failures, a state mismatch and invalid JSON abort the run before any QC or watermark row
is written. The response is read into the records in `BAQU/Entities/PersonDto.cs`; see
the [developer guide](./docs/developer-guide.md#people-api).

### Exit codes and logging

| Code | Meaning |
|---|---|
| 0 | Completed, including a run with no eligible rows. |
| 1 | Failure, including invalid configuration or a held lock. |
| 130 | Cancelled (SIGTERM or Ctrl+C), which propagates through SQL and HTTP. |

Console output is JSON. `BatchStarted`, `BatchSucceeded`, `BatchFailed` and
`BatchCancelled` carry the duration, and `BatchFailed` also logs the exception.
HttpClient logging is suppressed because request URLs contain person identifiers, and
the application does not log identifiers, tokens or connection strings. A failed run
does not prove that a commit did not reach SQL: see Failure and recovery in the
[operator guide](./docs/operator-guide.md#failure-and-recovery).

## Telemetry

When a connection string is configured, the job exports one `BAQU.Run` span through the
Azure Monitor trace exporter: the duration, the outcome (`batch.outcome`: `succeeded`,
`failed` or `cancelled`), the number of checks created (`checks.count`) and, on failure,
the exception type (`error.type`, never the message). The cloud role name is `BAQU`.
Spans are flushed when the job exits. There is no automatic SQL or HTTP dependency
collection, because People API request URLs contain person identifiers. Export is best
effort, not an audit store; the exception detail stays in the console log.

## Run locally

Directly, with the .NET 10 SDK, from the repository root. Set the required settings as
environment variables or, with `DOTNET_ENVIRONMENT=Development`, as user secrets
(`dotnet user-secrets set <key> <value> --project BAQU`):

```powershell
dotnet run --project BAQU -c Release
```

Do not point it at live systems unless the run is authorised: it writes to the QC
database.

## Container image

```powershell
docker build -t baqu:local .
# Startup smoke test with no configuration or network: exits 1 with ConfigurationInvalid.
docker run --rm --network none baqu:local
```

The image extends the Defra .NET parent images
([github.com/DEFRA/defra-docker-dotnetcore](https://github.com/DEFRA/defra-docker-dotnetcore)):
`defradigital/dotnetcore-development` to build and `defradigital/dotnetcore` to run, at
the pinned `PARENT_VERSION` build argument. It runs as the non-root `dotnet` user with
application files read-only, exposes no port, and has a finite entry point. ICU and
`tzdata` are installed in the production stage and invariant globalization is switched
off: `Microsoft.Data.SqlClient` does not support invariant mode, and `Options:TimeZoneId`
is resolved at startup. The `.dockerignore` is deny-by-default: a new source folder must
be added to it.

Build arguments: `NUGET_SOURCE` (an approved non-secret v3 feed URL; when unset the
restore sources configured in the build environment are used; never put credentials in
it) and `BUILD_VERSION`, `VCS_REF`, `BUILD_DATE`, which set the OCI image labels.

## Azure requirements

Run the image as a job with no arguments, parallelism 1 and automatic retries off. The
owner sets the schedule and approves the business time zone. The job needs `SELECT` on
the DAX table, `SELECT` and `INSERT` on `Check` and `WorkerServiceLog` and `INSERT` on
`BankAccount` in the QC database (no DDL), the `People.Read` app role on the People API,
and, when telemetry is on, Monitoring Metrics Publisher on Application Insights. Stop
the former Windows service first: it does not take the lock. The identity checklist,
acceptance steps, cutover and rollback are in the
[operator guide](./docs/operator-guide.md).

Not verified: schema compatibility, grants, network paths and TLS, timestamp semantics,
live People API behaviour, ingestion into Application Insights, alerts and cost.

## Azure infrastructure

`infra/` holds Bicep (Azure Verified Modules) for the job's platform resources, in a new
resource group: a user-assigned managed identity, Log Analytics and Application
Insights, a container registry, a Container Apps environment on an existing subnet and
the job. It never creates or changes a VNet, subnet, firewall or SQL database, and it
assigns no role on the People API or in SQL; the operator guide covers those. **It has
not been deployed.**

Copy `infra/main.parameters.example.json` to `infra/main.parameters.json` and fill it in.
The values are the settings in the table above plus the SQL server and database names,
the approved subnet and the job trigger. Deploy in two steps, because the job needs an
image that is only available after the registry exists:

1. Leave `containerImage` empty. This creates everything except the job.
2. Push the image to the new registry, set `containerImage` to its immutable tag or
   digest and deploy again. This creates the job.

```powershell
az deployment sub create --location <region> --template-file infra/main.bicep --parameters infra/main.parameters.json
```

Check the templates locally, without Azure access:

```powershell
bicep build infra/main.bicep --stdout > $null
bicep lint infra/main.bicep
```

## Troubleshooting

| Symptom | Cause |
|---|---|
| Exit 1, `ConfigurationInvalid` | The message names the missing or invalid setting. |
| `BatchFailed` with `BatchLockNotAcquired` | Another run holds the lock. Wait for it to finish. |
| `BatchFailed` with `SqlException` or `HttpRequestException` | The database is unreachable or a permission is missing, or the People API rejected the request. The logged exception has the detail. |

The [operator guide](./docs/operator-guide.md#routine-health-checks-and-diagnosis) has the
full symptom table.
