using BAQU.Entities;
using BAQU.Providers;
using BAQU.Repository;

namespace BAQU.Services;

public class ServiceLogService(IServiceLogRepository repository, IDateTimeProvider clock) : IServiceLogService
{
    public async Task<DateTime> GetLastChange(CancellationToken cancellationToken) =>
        await repository.GetLastChange(cancellationToken) ?? clock.Today.AddDays(-3);

    public void UpdateServiceLog(DateTime lastChange, int checksMadeCount) =>
        repository.AddServiceLogEntry(new ServiceLogs(LastChange: lastChange, Changes: checksMadeCount));
}
