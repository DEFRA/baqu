namespace BAQU.Services;

public interface IServiceLogService
{
    Task<DateTime> GetLastChange(CancellationToken cancellationToken);
    void UpdateServiceLog(DateTime lastChange, int checksMadeCount);
}
