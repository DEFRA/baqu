using BAQU.Data;
using BAQU.Entities;
using BAQU.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BAQU.Repository;

public class DAXRepository(IDbContextFactory<DAXContext> factory, IOptions<WorkerOptions> options) : IDAXRepository
{
    public async Task<(List<RSFDwhVendVendorBankAccountStaging> updatedAccounts,
        List<RSFDwhVendVendorBankAccountStaging> expiredAccounts)> Get(
        DateTime lastChange, DateTime cutoff, CancellationToken cancellationToken)
    {
        var updated = GetCategory(lastChange, cutoff, true, cancellationToken);
        var expired = GetCategory(lastChange, cutoff, false, cancellationToken);
        await Task.WhenAll(updated, expired);
        return (await updated, await expired);
    }

    private async Task<List<RSFDwhVendVendorBankAccountStaging>> GetCategory(
        DateTime lastChange, DateTime cutoff, bool updated, CancellationToken cancellationToken)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        return await SelectCategory(context.DAXVendBankAccount.AsNoTracking(), lastChange, cutoff,
            options.Value.ExcludeList, updated).ToListAsync(cancellationToken);
    }

    public static IQueryable<RSFDwhVendVendorBankAccountStaging> SelectCategory(
        IQueryable<RSFDwhVendVendorBankAccountStaging> source, DateTime lastChange, DateTime cutoff,
        List<string> excludedModifiers, bool updated)
    {
        var sentinel = new DateTime(1900, 1, 1);
        var eligible = source.Where(x => x.MODIFIEDDATETIME > lastChange && x.MODIFIEDDATETIME < cutoff
            && !excludedModifiers.Contains(x.MODIFIEDBY));
        return updated ? eligible.Where(x => x.EXPIRYDATE == sentinel)
            : eligible.Where(x => x.EXPIRYDATE != sentinel);
    }
}
