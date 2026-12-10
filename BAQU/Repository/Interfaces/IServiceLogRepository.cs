using BAQU.Entities;

namespace BAQU.Repository;

public interface IServiceLogRepository
{
    Task<DateTime?> GetLastChange(CancellationToken cancellationToken);
    void AddServiceLogEntry(ServiceLogs serviceLog);
}
