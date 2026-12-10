using BAQU.Entities;

namespace BAQU.Services;

public interface IDAXService
{
    Task<List<RSFDwhVendVendorBankAccountStaging>> GetQualityCheckData(
        DateTime lastChange, DateTime cutoff, CancellationToken cancellationToken);
}
