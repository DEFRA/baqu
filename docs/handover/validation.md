# Validation

What was run, with what result, and what was not. Every row is `Verified`, `Partly verified`, `Not verified`,
`Not applicable` or `For Atos`; `Verified` always names its evidence.

## Environment

| Item | Value |
|---|---|
| Machine | A Windows developer workstation. |
| Tools | .NET SDK 11.0.101 (builds `net10.0`), Docker 29.6.1 (Linux containers), Bicep CLI 0.48.1, PowerShell 7.6.11. |
| Database or other backing service | A local SQL Server 2025 Express instance holding two synthetic databases (DAX and QC, created from the application's own EF model, with synthetic rows) for the smoke tests; a disposable SQL Server 2022 container for the SQL integration tests. No real DAX, QC, People API, Entra ID or Azure resource was contacted. |
| Source | Branch `02-cloud-readiness`; the commit is in the `revision` label of the evidence image. |

## Build and unit tests (criteria 2 and 3)

| Check | Command | Result |
|---|---|---|
| Build | `dotnet build BAQU.sln -c Release --no-restore` | Verified. 0 warnings, 0 errors. |
| Unit tests | `dotnet test BAQU.sln -c Release --no-build --filter "Category!=SqlIntegration"` | Verified. 28 passed, 0 failed, 0 skipped. They use fakes and an in-memory HTTP handler. |
| SQL integration tests | `pwsh BAQU.Tests/Test-Sql.ps1` (starts a disposable SQL Server container) | Verified. 6 passed, 0 failed, 0 skipped: lock contention and release, checkpoint read only after the lock, commit of `Check`, `BankAccount` and the progress row together, rollback of all three when the progress insert fails, a reopened connection not accepted as the lock owner, and the DAX selection rules against real SQL. They need Docker and a cached `mcr.microsoft.com/mssql/server:2022-CU20-ubuntu-22.04` image, so they are not part of the default unit run. |
| Package audit | `dotnet list <project> package --vulnerable --include-transitive` and `--deprecated`, for `BAQU` and `BAQU.Tests` | Verified. No vulnerable and no deprecated packages. Point-in-time result from the configured package feed; it covers NuGet packages only. |
| Container image | `docker build --build-arg BUILD_VERSION=handover-1.0.0 --build-arg VCS_REF=<commit> --build-arg BUILD_DATE=<UTC date> -t baqu:handover-1.0.0 .` | Verified. The image builds. `docker image inspect` shows the labels `org.opencontainers.image.version=handover-1.0.0`, `revision` equal to the built commit, `created`, and `uk.gov.defra.parent-image=defradigital/dotnetcore:2.1.11-dotnet10.0`. It runs as uid 1000 (`dotnet`), `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false`, size about 137 MB. The tag `handover-1.0.0` is a proposal; the developer has not created it, and the final images are rebuilt from the tag. |
| Infrastructure templates | `bicep build infra/main.bicep` and `bicep lint infra/main.bicep` | Partly verified. Both succeed with the analyzer rules (unused parameters and variables, secure parameters and outputs) set to errors. Parameter binding was also checked with synthetic values for a deployment without an image, a manual job, a scheduled job in UK West with zones off, a schedule without a cron expression (rejected) and a missing subnet (rejected). Nothing was deployed and no what-if was run. |

## Smoke tests (criteria 4 and 5)

Run on the developer workstation, with the container image `baqu:handover-1.0.0` built from the commit under test,
against the local SQL Server Express instance described above and the synthetic data in it. Each run is one `docker run`
of the image with settings passed as environment variables. The QC tables were empty before the runs and were checked
again afterwards: 0 quality checks, 0 `BankAccount` rows and 0 `WorkerServiceLog` rows, because no run reached the write step.

| # | Smoke test | Result | Evidence |
|---|---|---|---|
| S1 | The image starts without any configuration. | Verified | Exit 1; one JSON line `ConfigurationInvalid` naming `Options:TimeZoneId`. |
| S2 | Real connection to the DAX and QC databases from the container, with every synthetic row excluded. | Verified | Exit 0 in about 3 seconds; `BatchStarted`, `QualityCheckBatchPrepared Count=0`, `BatchSucceeded`. Includes SQL authentication, TLS to the server, the watermark read on `WorkerServiceLog`, the DAX queries and taking the application lock. |
| S3 | Rows with a non-integer, empty or blank vendor account are skipped, and make no People API call. | Verified | Exit 0; one `QualityCheckNonIntegerVendorSkipped` with the vendor account and two `QualityCheckSourceRowSkipped`. |
| S4 | A row dated exactly at the business midnight is not selected (time zone `Europe/London`). | Verified | Exit 0, `Count=0`. |
| S5 | The business time zone sets the cutoff. A row one second before London midnight is selected in `Europe/London` and not in `Pacific/Pago_Pago`, which is still on the previous calendar date. | Verified | London: exit 1 at the People lookup (the row was selected). Pago_Pago: exit 0, `Count=0`. |
| S6 | Selected rows but no People API credential: the run fails and writes nothing. | Verified | Exit 1; `BatchFailed` with `CredentialUnavailableException`; 0 rows in `Check`, `BankAccount` and `WorkerServiceLog` afterwards. |
| S7 | Lock held by another SQL session. | Verified | Exit 1 in under 2 seconds; `BatchFailed` with `InvalidOperationException` (`BatchLockNotAcquired`). The lock was visible on the server and the next run, after the holder ended, exited 0. |
| S8 | `--read-only --cap-drop ALL --security-opt no-new-privileges`. | Verified | Exit 0, same output as S2. |
| S9 | A stray command-line argument (`--force`) is ignored. | Verified | Exit 0, same output as S2. |
| S10 | An invalid People API URL (`http://`) or an invalid telemetry identity fails fast. | Verified | Exit 1 in under 1 second with `ConfigurationInvalid` and the setting named. |
| S11 | Telemetry on, with an ingestion endpoint that is not reachable. | Verified | Exit 0 in about 3 seconds, no hang at exit. Nothing was sent to a real Application Insights resource. |
| S12 | Valid rows, a real People API response and the write path (creating quality checks and the watermark) run in the container. | Not verified | No People API or token source was available, so no run reached the write step. The write path is covered by the unit tests and the SQL integration tests only. Carried to [integrations.md](./integrations.md). |
| S13 | Deployment of the infrastructure and a job run on Azure Container Apps. | For Atos | Needs an Azure environment. |

## Findings during validation

- With `INSERT` alone on `Check`, the QC login failed with error 229 ("The SELECT permission was denied"), because EF reads
  each generated key back. The grants in the operator guide state `SELECT` and `INSERT` on `Check` and `WorkerServiceLog`.
- The production base image enables invariant globalization, and `Microsoft.Data.SqlClient` does not support it: the first
  container run against SQL failed with "Globalization Invariant Mode is not supported". The Dockerfile turns it off and
  installs ICU.

## Not verified

- A live People API response, a token acquired with a managed identity, and the full write path with a real response.
- Azure SQL with a managed identity login, the grants with a least-privilege login for the lock ownership check, and a
  transient connection error such as a database that is resuming (the connect retry).
- Application Insights ingestion with local authentication disabled.
- Operating system and .NET runtime vulnerabilities in the image.
- Deployment of the Bicep templates, the job on Azure Container Apps, its schedule and its network path.

These are carried to [integrations.md](./integrations.md) and [known-limitations.md](./known-limitations.md).
