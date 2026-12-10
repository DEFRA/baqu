using BAQU.Entities;
using BAQU.Providers;
using BAQU.Repository;
using BAQU.Services;
using BAQU.Workers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace BAQU.Tests;

public class BatchTests
{
    [Fact]
    public async Task Selection_PreservesStrictBoundsExclusionsSentinelAndStringPrecedence()
    {
        var lower = new DateTime(2026, 3, 26);
        var cutoff = lower.AddDays(3);
        var rows = new[]
        {
            Row("1", lower), Row("2", cutoff), Row("3", lower.AddHours(1), modifier: "excluded"),
            Row("007", lower.AddHours(2)), Row("007", lower.AddHours(3)),
            Row("007", lower.AddHours(4), expiry: cutoff.AddYears(1)),
            Row("7", lower.AddHours(5), expiry: cutoff.AddYears(1)),
            Row("7", lower.AddHours(6), expiry: lower),
            Row("4", lower.AddHours(7), expiry: lower)
        }.AsQueryable();
        var updated = DAXRepository.SelectCategory(rows, lower, cutoff, ["excluded"], true).ToList();
        var expired = DAXRepository.SelectCategory(rows, lower, cutoff, ["excluded"], false).ToList();
        Assert.Equal(2, updated.Count);
        Assert.Equal(4, expired.Count);
        var result = await new DAXService(new Source(updated, expired)).GetQualityCheckData(lower, cutoff, default);
        Assert.Equal(new[] { "007", "007", "7", "7", "4" }, result.Select(x => x.VENDACCOUNT));
    }

    [Fact]
    public async Task Preparation_PreservesProjectionAndPreparedWatermark_HandlesManagerFieldsSafely()
    {
        var writer = new Writer();
        var logs = new Logs();
        var person = new PersonDto("Example", "Alice", Manager: new ManagerDto(new ManagerNames("Example Bob", "Example", "Bob")));
        var service = new QualityCheckService(writer, new Person(person), logs, NullLogger<QualityCheckService>.Instance);
        var date = new DateTime(2026, 4, 3, 12, 31, 1, DateTimeKind.Unspecified);
        var count = await service.CreateQualityChecks([
            Row("0012", date), Row("not-an-integer", date.AddDays(1)), null!, Row("", date)
        ], date.AddDays(-1), default);
        Assert.Equal(1, count);
        var qc = Assert.Single(writer.Checks);
        Assert.Equal("Example, Alice", qc.PersonName);
        Assert.Equal("Example, Bob", qc.ManagerName);
        Assert.Equal(date, qc.DateQCCreated);
        Assert.Equal(12, qc.FRN);
        Assert.Equal(3, qc.CheckTypeId);
        Assert.False(qc.Archived);
        Assert.Equal((date, 1), Assert.Single(logs.Updates));
    }

    [Fact]
    public async Task Preparation_MissingNamesFollowLegacyFormat()
    {
        var writer = new Writer();
        var person = new PersonDto(Manager: new ManagerDto(new ManagerNames(DisplayName: "Synthetic Manager")));
        var service = new QualityCheckService(writer, new Person(person), new Logs(), NullLogger<QualityCheckService>.Instance);
        await service.CreateQualityChecks([Row("1", DateTime.Today)], DateTime.Today.AddDays(-1), default);
        var check = Assert.Single(writer.Checks);
        Assert.Equal(", ", check.PersonName);
        Assert.Equal("Unknown", check.ManagerName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneShot_EmptyAndAllInvalidSucceedWithoutProgress_WithInformationDisabled(bool invalid)
    {
        var writer = new Writer();
        var logs = new Logs();
        var mutex = new FakeLock();
        var clock = new Clock(new DateTime(2026, 3, 30, 12, 0, 0));
        // A row skipped for an invalid vendor must not trigger a People lookup, so a failing lookup is never reached.
        var qc = new QualityCheckService(writer, new Person(new PersonDto(), fail: invalid), logs, NullLogger<QualityCheckService>.Instance);
        var source = new Source(invalid ? [Row("invalid", clock.Now)] : [], []);
        var job = new QualityCheckJob(mutex, logs, new DAXService(source), qc, clock, NullLogger<QualityCheckJob>.Instance);
        Assert.Equal(0, await Worker.RunOnceAsync(job, NullLogger.Instance, default));
        Assert.Equal(1, source.Calls);
        Assert.Equal(clock.Now.Date, source.Cutoff);
        Assert.Equal(new[] { "acquire" }, mutex.Events);
        Assert.Empty(writer.Checks);
        Assert.Empty(logs.Updates);
        Assert.Equal(0, writer.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneShot_SuccessOrErrorRunsExactlyOnce(bool error)
    {
        var mutex = new FakeLock();
        var writer = new Writer();
        var logs = new Logs();
        var qc = new QualityCheckService(writer, new Person(new PersonDto(), error), logs, NullLogger<QualityCheckService>.Instance);
        var job = new QualityCheckJob(mutex, logs, new DAXService(new Source([Row("1", DateTime.Today.AddHours(-1))], [])),
            qc, new Clock(DateTime.Today), NullLogger<QualityCheckJob>.Instance);
        Assert.Equal(error ? 1 : 0, await Worker.RunOnceAsync(job, NullLogger.Instance, default));
        Assert.Equal(1, mutex.Events.Count(x => x == "acquire"));
        Assert.Equal(error ? 0 : 1, writer.Calls);
        Assert.Equal(error ? 0 : 1, logs.Updates.Count);
    }

    [Fact]
    public async Task Cancellation_PropagatesToPreparation_AndPreventsWrites()
    {
        using var cts = new CancellationTokenSource();
        var writer = new Writer();
        var qc = new QualityCheckService(writer, new CancellingPerson(cts), new Logs(), NullLogger<QualityCheckService>.Instance);
        var job = new QualityCheckJob(new FakeLock(), new Logs(), new DAXService(new Source([Row("1", DateTime.Today)], [])),
            qc, new Clock(DateTime.Today), NullLogger<QualityCheckJob>.Instance);
        Assert.Equal(130, await Worker.RunOnceAsync(job, NullLogger.Instance, cts.Token));
        Assert.Equal(0, writer.Calls);
    }


    [Fact]
    public async Task Checkpoint_WithoutProgressRows_IsBusinessMidnightMinusThreeDays()
    {
        var service = new ServiceLogService(new LogRepository(), new Clock(new DateTime(2026, 10, 25, 14, 30, 0)));
        Assert.Equal(new DateTime(2026, 10, 22), await service.GetLastChange(default));
    }

    [Fact]
    public void Clock_UsesTheConfiguredZoneAndKeepsSqlDateKind()
    {
        // 2026-03-29 01:30 UTC is 02:30 in London, because daylight saving has just started.
        var clock = new DateTimeProvider(Options.Create(new WorkerOptions { TimeZoneId = "Europe/London" }),
            new FrozenTime(DateTimeOffset.Parse("2026-03-29T01:30:00Z")));
        Assert.Equal(2, clock.Now.Hour);
        Assert.Equal(DateTimeKind.Unspecified, clock.Now.Kind);
    }

    internal static RSFDwhVendVendorBankAccountStaging Row(string vendor, DateTime modified,
        DateTime? expiry = null, string modifier = "synthetic") => new()
        {
            VENDACCOUNT = vendor, MODIFIEDDATETIME = modified, MODIFIEDBY = modifier,
            EXPIRYDATE = expiry ?? new DateTime(1900, 1, 1), BUSINESSNAME = "Synthetic business"
        };

    internal sealed class Clock(DateTime now) : IDateTimeProvider { public DateTime Now => now; }
    private sealed class FrozenTime(DateTimeOffset instant) : TimeProvider { public override DateTimeOffset GetUtcNow() => instant; }
    internal sealed class Person(PersonDto user, bool fail = false) : IPeopleService
    {
        public Task<PersonDto> GetPerson(string id, CancellationToken token) =>
            fail ? throw new HttpRequestException("SyntheticAuthFailure") : Task.FromResult(user);
    }
    private sealed class CancellingPerson(CancellationTokenSource cts) : IPeopleService
    {
        public Task<PersonDto> GetPerson(string id, CancellationToken token)
        {
            cts.Cancel();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException();
        }
    }
    internal sealed class Writer : IQualityCheckDBRepository
    {
        public List<QualityCheckDetails> Checks { get; } = [];
        public int Calls { get; private set; }
        public void AddQualityChecks(IEnumerable<QualityCheckDetails> checks) => Checks.AddRange(checks);
        public Task SaveQualityChecks(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Calls++;
            return Task.CompletedTask;
        }
    }
    internal sealed class Logs : IServiceLogService
    {
        public List<(DateTime, int)> Updates { get; } = [];
        public Task<DateTime> GetLastChange(CancellationToken token) => Task.FromResult(new DateTime(2026, 1, 1));
        public void UpdateServiceLog(DateTime last, int count) => Updates.Add((last, count));
    }
    private sealed class LogRepository : IServiceLogRepository
    {
        public DateTime? LastChange { get; set; }
        public Task<DateTime?> GetLastChange(CancellationToken token) => Task.FromResult(LastChange);
        public void AddServiceLogEntry(ServiceLogs log) => throw new NotSupportedException();
    }
    internal sealed class Source(List<RSFDwhVendVendorBankAccountStaging> updated,
        List<RSFDwhVendVendorBankAccountStaging> expired) : IDAXRepository
    {
        public int Calls { get; private set; }
        public DateTime Cutoff { get; private set; }
        public Task<(List<RSFDwhVendVendorBankAccountStaging>, List<RSFDwhVendVendorBankAccountStaging>)> Get(
            DateTime last, DateTime cutoff, CancellationToken token)
        {
            Calls++;
            Cutoff = cutoff;
            return Task.FromResult((updated, expired));
        }
    }
    internal sealed class FakeLock : IQualityCheckLock
    {
        public List<string> Events { get; } = [];
        public Task AcquireAsync(CancellationToken token) { Events.Add("acquire"); return Task.CompletedTask; }
        public Task EnsureHeldAsync(CancellationToken token) { Events.Add("ensure"); return Task.CompletedTask; }
    }
}
