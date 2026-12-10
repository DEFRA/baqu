using BAQU.Entities;
using BAQU.Repository;

namespace BAQU.Services;

public class DAXService(IDAXRepository repository) : IDAXService
{
    public async Task<List<RSFDwhVendVendorBankAccountStaging>> GetQualityCheckData(
        DateTime lastChange, DateTime cutoff, CancellationToken cancellationToken)
    {
        var (updated, expired) = await repository.Get(lastChange, cutoff, cancellationToken);

        var updatedVendors = new HashSet<string>(updated.Select(x => x.VENDACCOUNT));
        updated.AddRange(expired.Where(x => !updatedVendors.Contains(x.VENDACCOUNT)));
        
        return updated;
    }
}
