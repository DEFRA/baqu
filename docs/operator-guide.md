# Operator guide: Azure Container Apps

For teams moving BAQU from a Windows service to the supplied Linux container, run as an Azure Container Apps (ACA) job.
Use the README for [configuration](../README.md#configuration) and [local commands](../README.md#run-locally), and the
[developer guide](./developer-guide.md) for implementation details.

**Status:** Azure deployment and live integrations have not been verified. This is a runbook for the receiving team's
deployment and acceptance, not a claim that the environment, alerts or recovery procedures already exist. A Bicep template
for the platform resources is supplied under [infra](../infra/); delivery pipelines are not part of this repository.

## The operating model has changed

| Windows server habit | Container Apps equivalent |
|---|---|
| Install and patch the service on a server | Build and test a replacement image, push it to the registry and deploy it. |
| A long-running service with its own cron schedule and a `--force` switch | A job that runs once and exits. The platform owns the schedule, and a manual start replaces `--force`. |
| `appsettings.json` and `secrets.json` on the server | Non-secret settings as environment variables; any secret as a Key Vault reference. |
| An API key for the People API and a database login | An Entra ID managed identity with the People API app role. |
| Windows Event Log | The ACA console and system logs, Log Analytics and Application Insights. |

Containers and their filesystems are replaceable. The job keeps no local state: everything it needs to remember is in the
QC database.

## Deployment model and ownership

| Item | Setting or owner |
|---|---|
| Job | An ACA job running `dotnet BAQU.dll` from the BAQU image, with no arguments (the command line is ignored). It has no ingress, port or probes. |
| Trigger | A schedule or a manual start. The platform owner sets the cron expression, which ACA evaluates in UTC. |
| Replicas | One replica, parallelism 1. A second run is refused by the lock, not queued. |
| Retries | Leave automatic job retries off until the DBA and owner have accepted replay safety (see Failure and recovery). |
| Configuration | Environment variables from the README table. The platform team supplies the values. |
| Database | The database team owns the schema, grants and the SQL login or managed identity. The job runs no migrations. |
| Image | Built from the repository Dockerfile at a pinned `PARENT_VERSION`, run as the non-root `dotnet` user with a read-only filesystem. |

### Identity and permission checklist

| Need | Requirement |
|---|---|
| DAX database | A login or managed identity with `SELECT` on `RSFDwhVendVendorBankAccountStaging`. |
| QC database | `SELECT` and `INSERT` on `Check` and `WorkerServiceLog`, and `INSERT` on `BankAccount`. EF reads each generated key back, so `INSERT` alone on `Check` fails with "The SELECT permission was denied". No DDL rights. |
| Application lock | `sp_getapplock` and `APPLOCK_MODE` are used with the `public` principal. Taking the lock was verified locally with a SQL login that holds only the grants above; the `APPLOCK_MODE` check with such a login, and both on Azure SQL, are not verified. |
| SQL authentication | With a managed identity, use `Authentication=Active Directory Managed Identity;User Id=<identity-client-id>;Encrypt=Mandatory;TrustServerCertificate=False` in `ConnectionStrings__DAX` and `ConnectionStrings__QC`. `User Id` is the client ID, not the object ID. Both strings must name the server and the database. Never put a SQL password in an image or a plain setting. |
| People API | The job's identity needs the People API's `People.Read` app role. `PeopleApi__Scope` is `api://<people-api-client-id>/.default`. If the job uses a user-assigned identity, set `PeopleApi__ManagedIdentityClientId` to its client ID; otherwise the system-assigned identity is used. See below. |
| Telemetry | The identity named in `Telemetry__ManagedIdentityClientId` has Monitoring Metrics Publisher on Application Insights. Without it, connection-string-only ingestion needs local authentication enabled. |
| Network | Outbound access to the two SQL servers, to the People API over HTTPS, to `login.microsoftonline.com` and, when telemetry is on, to the Application Insights ingestion endpoint. |
| Time zone | `Options__TimeZoneId` names the zone whose dates match the SQL timestamps, for example `Europe/London`. The image includes `tzdata`. |

### People API role

The People API accepts only Entra ID bearer tokens that carry `People.Read` or `People.Admin`. Give each consumer its own
identity: do not share one between applications.

1. Use a managed identity for the job (user-assigned if it must be granted before the job exists).
2. Ask the People API's operator to assign the identity to the `People.Read` role; its repository describes the grant
   script for this. An identity existing does not mean it holds the role. A token that was issued before a change stays
   valid until it expires.
3. Set `PeopleApi__BaseUrl` and `PeopleApi__Scope` from the People API's registration. Confirm the live role values with
   its operator, because they are configurable per environment.

Check the result with a small run: a 401 or 403 in the job log means the role is missing or the scope is wrong.

## First deployment and release acceptance

A Bicep template for the resources this section describes is in `infra/` (see the README); it has not been deployed. It
provisions the job with no ingress, parallelism 1 and retries off, and leaves the schedule, business time zone, replica
timeout, SQL server and database names and subnet as explicit inputs. Its two steps matter here: the first deployment creates
the registry and everything else except the job, and the job is created by a second deployment once the image is pushed.

1. Build the image and scan it. The Defra parent image's documentation describes the scanning checks. Push it to the
   registry. Package audits cover NuGet packages only, not the operating system or the .NET runtime in the image.
2. Confirm the QC and DAX tables match the mapping and that the grants above exist. The job never creates or changes
   tables.
3. Create the settings, identities, role assignments and secret references above.
4. Create the ACA job with no arguments, parallelism 1 and replica retries off. Start it **manually** first.
5. Check a manual run against a non-production copy of the data:
   - exit code 0 and `BatchSucceeded` in the console log;
   - the expected number of new rows in `Check` and `BankAccount`, and one new `WorkerServiceLog` row with the batch's
     maximum modification date and the number of checks;
   - person and manager names that match the People API, and `", "` or `"Unknown"` only for users it does not return;
   - a second manual run that writes nothing, because the watermark has moved;
   - with two runs started together, the second fails at once with `BatchLockNotAcquired`.
6. Agree the schedule, the business time zone and the daylight-saving behaviour with the owner, then enable the schedule.
7. Review the logs, telemetry ingestion and the alerts you intend to rely on. The job does not publish its own alerts.

### Cutover from the former service

1. Stop the former Windows service and keep it stopped. It does not take the lock, so it could run at the same time and
   create duplicates.
2. Do not clear `WorkerServiceLog`. It is shared with the former service, so the job continues from its last row. With an
   empty table the first run processes the last three days.
3. Remove the old `ExecutionSchedule` setting and any People database connection string from the new environment; the job
   ignores them.

## Routine health checks and diagnosis

Each run logs JSON lines: `BatchStarted`, then `BatchSucceeded`, `BatchFailed` (with the exception) or `BatchCancelled`, each
with the duration. A skipped row is logged with its vendor account.

| Symptom | Check |
|---|---|
| Execution fails at once, exit 1, `ConfigurationInvalid` | The message names the missing or invalid setting: `Options__TimeZoneId`, `ConnectionStrings__DAX` or `__QC`, `PeopleApi__BaseUrl`, `PeopleApi__Scope`, `Telemetry__ManagedIdentityClientId`. Failures do not echo values. |
| Exit 1, `BatchLockNotAcquired` | Another run holds the lock. Wait for it. A crashed run frees the lock when its SQL session ends; there is nothing to clear by hand. |
| Exit 1, `SqlException` | The database is unreachable, or login or permissions failed. The logged exception has the number and text. Connecting is retried five times, ten seconds apart, for transient errors only. |
| Exit 1, `SELECT permission was denied` | The QC identity lacks `SELECT` on `Check` or `WorkerServiceLog`. |
| Exit 1, `HttpRequestException` with 401 or 403 | The People API role is not assigned to the job's identity, or `PeopleApi__Scope` is wrong. |
| Exit 1, `CredentialUnavailableException` or `AuthenticationFailedException` | No usable identity for the People token: check that the identity is attached to the job and `PeopleApi__ManagedIdentityClientId`. |
| Exit 1, state mismatch or invalid JSON from the People API | The People API or something in front of it is changing the response. |
| Exit 0 but no new rows | Nothing changed since the last watermark, all rows were excluded or skipped, or the time zone is wrong. Compare the latest `WorkerServiceLog.LastChange` with the DAX `MODIFIEDDATETIME` values. |
| Rows have `", "` or `"Unknown"` names | The People API returned no match for that modifier, or the manager lacks a name. |
| Exit 130 | The platform stopped the job (for example a timeout or a revision change). Uncommitted work is discarded; check the newest `WorkerServiceLog` row as in Failure and recovery, then start the job again. |
| No telemetry | `APPLICATIONINSIGHTS_CONNECTION_STRING` is not set, the identity lacks the role, or ingestion is blocked. Telemetry is best effort and not an audit store; the QC tables and the console log remain authoritative. |

Alert on a failed job execution and on a schedule that did not start. A run with no new data is an ordinary success.

## Failure and recovery

The checks and the watermark row are saved by one `SaveChanges`, so a run either commits both or neither. A failure
before the save leaves the database unchanged.

After a failed run, check whether it reached the database:

1. Read the newest row of `WorkerServiceLog`. If its time matches the failed run, the commit succeeded even though the
   job reported a failure (for example a connection dropped while confirming it).
2. If there is no new row, nothing was written. Fix the cause and start the job again.
3. If the picture is unclear, compare the newest `BankAccount.DateQCCreated` with the newest `WorkerServiceLog.LastChange`
   and involve the database owner before restarting.

A rerun starts from the saved watermark, so it does not repeat rows that were committed. Even so, keep automatic retries off
until the owner has accepted this.

## Releases, scaling and rollback

- **Releases:** build and test a new image, scan it, then point the job at it. No migration step is needed.
- **Scaling:** there is nothing to scale. Keep parallelism at 1; the lock makes a second concurrent run fail.
- **Duration:** the job makes one People API request per eligible row, one after another, so a large backlog (for example
  after a long outage) takes longer. Set the job timeout above the expected duration.

### Rollback checklist

1. Disable the schedule and wait for a running execution to end.
2. Point the job at the previous image. The schema has not changed, so there is nothing to undo in the database.
3. To return to the former Windows service, make sure no job execution is running, then start the service. It continues
   from the shared `WorkerServiceLog`. Never run both.
4. Run the job manually, check the result as in the acceptance steps, then re-enable the schedule.
5. Record the cause before attempting the release again.

## Secret and key maintenance

- **No application secrets by design.** Use managed identities for SQL, the People API and telemetry.
- **If SQL authentication is used instead,** keep the password in Key Vault, reference it from the job's settings, and
  rotate it there. Restart the job so the new value is injected.
- **Managed identities:** keep the roles listed in the checklist on the same identities the settings name.
- **Package and image patches:** rebuild and scan the image regularly. NuGet package audits (`dotnet list package
  --vulnerable --include-transitive`) do not cover Alpine or the .NET runtime in the parent image.

## Platform references

- [Jobs in Azure Container Apps](https://learn.microsoft.com/azure/container-apps/jobs)
- [Manage secrets in Azure Container Apps](https://learn.microsoft.com/azure/container-apps/manage-secrets)
- [Managed identities in Azure Container Apps](https://learn.microsoft.com/azure/container-apps/managed-identity)
- [Connect to Azure SQL with a managed identity](https://learn.microsoft.com/azure/azure-sql/database/authentication-azure-ad-user-assigned-managed-identity)
- [Add app roles to an application (Microsoft Entra)](https://learn.microsoft.com/entra/identity-platform/howto-add-app-roles-in-apps)
- [Enable Azure Monitor OpenTelemetry](https://learn.microsoft.com/azure/azure-monitor/app/opentelemetry-enable)
- [Deploy resources to a subscription with Bicep](https://learn.microsoft.com/azure/azure-resource-manager/bicep/deploy-to-subscription)
- [Azure Verified Modules registry](https://aka.ms/avm)
