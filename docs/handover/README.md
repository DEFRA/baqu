# Handover package: BAQU

This folder is the evidence for the agreed Definition of Done (DoD). Each row below points to where the evidence is.
Status values: `Verified`, `Partly verified`, `Not verified`, `Not applicable`, `For Atos`.

| # | Criterion | Status | Evidence and notes |
|---|---|---|---|
| 1 | Code modernization | Verified | Repository `DEFRA/baqu`, branch `02-cloud-readiness`. The .NET 8 Windows service with its own cron loop became a .NET 10 one-shot container job. EF Core 9 became 10; the former `People` database lookup became an HTTPS call to the People API with an Entra ID bearer token and small response records; the quality checks and the watermark are saved in one transaction under a SQL application lock; the clock comes from a configured business time zone; optional Azure Monitor tracing; Bicep for the platform resources. The application had no tests; unit and SQL integration tests were added. Run, configure and operate: [README](../../README.md), [developer guide](../developer-guide.md), [operator guide](../operator-guide.md). |
| 2 | Build validation | Verified | `dotnet build` of `BAQU.sln` in Release: 0 warnings, 0 errors; the container image builds with version labels; the Bicep templates build and lint. Commands and results in [validation.md](./validation.md). |
| 3 | Unit testing | Verified | 28 unit tests passed, 0 failed, 0 skipped; 6 SQL integration tests passed against a disposable SQL Server container (they need Docker and a cached SQL Server image, so they are not in the default run). Commands and results: [validation.md](./validation.md). |
| 4 | Functional validation | Partly verified | 13 smoke tests on the container image against a local SQL Server Express with synthetic data: 11 verified, 1 not verified (the full write path with a real People response), 1 for Atos. Not covered: a live People API and the real data. See [validation.md](./validation.md). |
| 5 | System validation | Partly verified | The image was started for real against a local SQL Server Express (connection, queries, lock, time-zone cutoff, fail-safe behaviour, hardened container flags). It was not run on Azure or against a real People API. See [validation.md](./validation.md). |
| 6 | Dependencies and integrations | Partly verified | Nine dependencies listed with what was checked and what Atos must test: [integrations.md](./integrations.md). |
| 7 | Accessibility | Not applicable | The application has no user interface: [assessment-not-applicable.md](../accessibility/assessment-not-applicable.md). |
| 8 | Defect handling | Verified | 16 open items and residual risks, each with origin, impact and disposition: [known-limitations.md](./known-limitations.md). |
| 9 | Handover package | Verified | This folder, plus the [README](../../README.md) and the [operator](../operator-guide.md) and [developer](../developer-guide.md) guides. |
| 10 | Version identification | Partly verified | The evidence image `baqu:handover-1.0.0` carries the `org.opencontainers.image.*` labels (version, revision, created), see [validation.md](./validation.md). The tag `handover-1.0.0` is proposed and not created: the developer creates it and rebuilds the image from it. |

## How to read this package

1. Start with this table, then [validation.md](./validation.md) for what was run.
2. Use [integrations.md](./integrations.md) as the test list for downstream environments.
3. Use [known-limitations.md](./known-limitations.md) for what is open and who owns it.
