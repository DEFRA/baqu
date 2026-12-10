using BAQU.Entities;

namespace BAQU.Repository;

public interface IQualityCheckDBRepository
{
    void AddQualityChecks(IEnumerable<QualityCheckDetails> checks);
    Task SaveQualityChecks(CancellationToken cancellationToken);
}
