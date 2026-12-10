using BAQU.Entities;

namespace BAQU.Repository;

public interface IDAXRepository
{
    Task<(List<RSFDwhVendVendorBankAccountStaging> updatedAccounts,
        List<RSFDwhVendVendorBankAccountStaging> expiredAccounts)> Get(
        DateTime lastChange, DateTime cutoff, CancellationToken cancellationToken);
}
