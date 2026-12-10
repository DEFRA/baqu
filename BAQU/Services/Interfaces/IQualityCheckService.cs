using BAQU.Entities;

namespace BAQU.Services;

public interface IQualityCheckService
{
    Task<int> CreateQualityChecks(List<RSFDwhVendVendorBankAccountStaging> accounts,
        DateTime lastChange, CancellationToken cancellationToken);
}
