using BAQU.Data;
using BAQU.Entities;

namespace BAQU.Repository;

public class QualityCheckDBRepository(QualityCheckDBContext context, IQualityCheckLock jobLock) : IQualityCheckDBRepository
{
    public void AddQualityChecks(IEnumerable<QualityCheckDetails> checks) =>
        context.QualityCheckDetails.AddRange(checks);

    // One SaveChanges is a single transaction, so the checks and the progress entry commit together.
    public async Task SaveQualityChecks(CancellationToken cancellationToken)
    {
        await jobLock.EnsureHeldAsync(cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
    }
}
