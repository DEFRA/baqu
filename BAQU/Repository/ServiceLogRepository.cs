using BAQU.Data;
using BAQU.Entities;
using Microsoft.EntityFrameworkCore;

namespace BAQU.Repository;

public class ServiceLogRepository(QualityCheckDBContext context) : IServiceLogRepository
{
    public Task<DateTime?> GetLastChange(CancellationToken cancellationToken) =>
        context.ServiceLog.AsNoTracking().MaxAsync(x => (DateTime?)x.LastChange, cancellationToken);

    public void AddServiceLogEntry(ServiceLogs serviceLog) => context.ServiceLog.Add(serviceLog);
}
