using System.Diagnostics;
using BAQU.Services;
using BAQU.Telemetry;

namespace BAQU.Workers;

public static class Worker
{
    public static async Task<int> RunOnceAsync(IQualityCheckJob job, ILogger logger, CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew();
        using var activity = ApplicationTelemetry.Source.StartActivity("BAQU.Run");

        logger.LogInformation("BatchStarted");

        try
        {
            await job.RunAsync(cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            activity?.SetTag("batch.outcome", "succeeded");
            activity?.SetStatus(ActivityStatusCode.Ok);
            logger.LogInformation("BatchSucceeded DurationMilliseconds={DurationMilliseconds}", elapsed.ElapsedMilliseconds);
            
            return 0;
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            activity?.SetTag("batch.outcome", "cancelled");
            activity?.SetStatus(ActivityStatusCode.Error);
            logger.LogWarning("BatchCancelled DurationMilliseconds={DurationMilliseconds}", elapsed.ElapsedMilliseconds);
            return 130;
        }
        catch (Exception exception)
        {
            // The type only: the exception message stays in the console log, not in telemetry.
            activity?.SetTag("batch.outcome", "failed");
            activity?.SetTag("error.type", exception.GetType().FullName);
            activity?.SetStatus(ActivityStatusCode.Error);
            logger.LogError(exception, "BatchFailed FailureType={FailureType} DurationMilliseconds={DurationMilliseconds}; reconcile before rerun",
                exception.GetType().Name, elapsed.ElapsedMilliseconds);
            return 1;
        }
    }
}
