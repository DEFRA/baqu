using BAQU.Entities;
using BAQU.Repository;

namespace BAQU.Services;

public class QualityCheckService(IQualityCheckDBRepository repository, IPeopleService people,
    IServiceLogService progress, ILogger<QualityCheckService> logger) : IQualityCheckService
{
    public async Task<int> CreateQualityChecks(List<RSFDwhVendVendorBankAccountStaging> accounts,
        DateTime lastChange, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accounts);

        var checks = new List<QualityCheckDetails>();
        
        foreach (var account in accounts)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (account is null || string.IsNullOrWhiteSpace(account.VENDACCOUNT))
            {
                logger.LogWarning("QualityCheckSourceRowSkipped");
                continue;
            }

            if (!int.TryParse(account.VENDACCOUNT, out var vendor))
            {
                logger.LogWarning("QualityCheckNonIntegerVendorSkipped VendAccount={VendAccount}", account.VENDACCOUNT);
                continue;
            }

            var person = await people.GetPerson(account.MODIFIEDBY ?? "Unknown", cancellationToken);

            checks.Add(new QualityCheckDetails
            {
                PersonName = $"{person.Surname}, {person.GivenName}",
                FRN = vendor,
                BusinessName = account.BUSINESSNAME ?? "Unknown",
                ManagerName = ManagerName(person.Manager),
                DateQCCreated = account.MODIFIEDDATETIME
            });
        }

        if (checks.Count == 0)
            return 0;

        var maxModified = checks.Max(x => x.DateQCCreated);
        if (maxModified < lastChange)
            maxModified = lastChange;

        repository.AddQualityChecks(checks);
        progress.UpdateServiceLog(maxModified, checks.Count);

        await repository.SaveQualityChecks(cancellationToken);

        return checks.Count;
    }

    private static string ManagerName(ManagerDto? manager) =>
        manager?.AdditionalData is { DisplayName: not null, Surname: not null, GivenName: not null } names
            ? $"{names.Surname}, {names.GivenName}"
            : "Unknown";
}
