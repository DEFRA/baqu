using System.Diagnostics;
using BAQU.Providers;
using BAQU.Repository;

namespace BAQU.Services;

public interface IQualityCheckJob
{
    Task RunAsync(CancellationToken cancellationToken);
}

public sealed class QualityCheckJob(IQualityCheckLock jobLock, IServiceLogService progress,
    IDAXService dax, IQualityCheckService qualityChecks, IDateTimeProvider clock,
    ILogger<QualityCheckJob> logger) : IQualityCheckJob
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // The lock is held by the QC connection and released when the scope disposes the context.
        await jobLock.AcquireAsync(cancellationToken);
        var lastChange = await progress.GetLastChange(cancellationToken);
        var accounts = await dax.GetQualityCheckData(lastChange, clock.Today, cancellationToken);
        var count = await qualityChecks.CreateQualityChecks(accounts, lastChange, cancellationToken);
        logger.LogInformation("QualityCheckBatchPrepared Count={Count}", count);
        Activity.Current?.SetTag("checks.count", count);
    }
}
