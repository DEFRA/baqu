using System.Text.RegularExpressions;
using BAQU.Data;
using BAQU.Entities;
using BAQU.Repository;
using BAQU.Services;
using BAQU.Workers;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace BAQU.Tests;

[Trait("Category", "SqlIntegration")]
public class SqlIntegrationTests : IAsyncLifetime
{
    private readonly string _database = "baqu_test_" + Guid.NewGuid().ToString("N");
    private string _master = "";
    private string _connection = "";

    public async Task InitializeAsync()
    {
        var raw = Environment.GetEnvironmentVariable("BAQU_TEST_SQL_CONNECTION_STRING");
        Assert.False(string.IsNullOrWhiteSpace(raw),
            "SQL tests require the owned disposable SQL helper. Run BAQU.Tests\\Test-Sql.ps1; these tests are not silently skipped.");
        var settings = new SqlConnectionStringBuilder(raw);
        Assert.Matches(new Regex(@"\A127\.0\.0\.1,\d+\z"), settings.DataSource);
        Assert.Equal("master", settings.InitialCatalog);
        _master = raw!;
        await Execute(_master, $"CREATE DATABASE [{_database}]");
        settings.InitialCatalog = _database;
        _connection = Settings.QcConnectionString(settings.ConnectionString);
        await using var context = Context();
        await context.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        if (_master.Length != 0)
            await Execute(_master, $"IF DB_ID('{_database}') IS NOT NULL BEGIN ALTER DATABASE [{_database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_database}]; END");
    }

    [Fact]
    public async Task Lock_ContendsWhileHeld_AndIsReleasedWhenTheContextIsDisposed()
    {
        await using (var owner = Context())
        {
            await Lock(owner).AcquireAsync(default);
            await Lock(owner).EnsureHeldAsync(default);
            await using var contender = Context();
            await Assert.ThrowsAsync<InvalidOperationException>(() => Lock(contender).AcquireAsync(default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Lock(contender).EnsureHeldAsync(default));
        }
        await using var next = Context();
        await Lock(next).AcquireAsync(default);
    }

    [Fact]
    public async Task ReopenedConnectionIsNotTreatedAsLockOwner_AndNothingIsWritten()
    {
        await using var context = Context();
        var jobLock = Lock(context);
        await jobLock.AcquireAsync(default);
        await context.Database.CloseConnectionAsync();
        await context.Database.OpenConnectionAsync();
        var repository = new QualityCheckDBRepository(context, jobLock);
        repository.AddQualityChecks([new QualityCheckDetails()]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.SaveQualityChecks(default));
        await using var verification = Context();
        Assert.Equal(0, await verification.Set<QualityCheck>().CountAsync());
    }

    [Fact]
    public async Task CheckpointReadOccursOnlyAfterAcquiringLock()
    {
        await using var ownerContext = Context();
        await Lock(ownerContext).AcquireAsync(default);
        await using var blockedContext = Context();
        var progress = new ReadTrap();
        var job = new QualityCheckJob(Lock(blockedContext), progress,
            new DAXService(new BatchTests.Source([], [])),
            new QualityCheckService(new BatchTests.Writer(), new BatchTests.Person(new PersonDto()), progress,
                NullLogger<QualityCheckService>.Instance),
            new BatchTests.Clock(DateTime.Today), NullLogger<QualityCheckJob>.Instance);
        Assert.Equal(1, await Worker.RunOnceAsync(job, NullLogger.Instance, default));
        Assert.False(progress.Read);
    }

    [Fact]
    public async Task SuccessfulBatch_CommitsBothExistingTptTablesAndProgress()
    {
        await using var context = Context();
        var jobLock = Lock(context);
        await jobLock.AcquireAsync(default);
        var progress = new ServiceLogService(new ServiceLogRepository(context), new BatchTests.Clock(DateTime.Today));
        var service = new QualityCheckService(new QualityCheckDBRepository(context, jobLock),
            new BatchTests.Person(new PersonDto("Synthetic", "Person")), progress,
            NullLogger<QualityCheckService>.Instance);
        var stamp = new DateTime(2026, 12, 1, 13, 30, 0);
        Assert.Equal(2, await service.CreateQualityChecks([
            BatchTests.Row("01", stamp), BatchTests.Row("1", stamp.AddMinutes(1))
        ], stamp.AddDays(-1), default));
        await using var verification = Context();
        Assert.Equal(2, await verification.Set<QualityCheck>().CountAsync());
        Assert.Equal(2, await verification.QualityCheckDetails.CountAsync());
        var log = await verification.ServiceLog.SingleAsync();
        Assert.Equal(stamp.AddMinutes(1), log.LastChange);
        Assert.Equal(2, log.Changes);
    }

    [Fact]
    public async Task ProgressInsertFailure_RollsBackQcAndWatermark_AndReleasesForNextExecution()
    {
        await Execute(_connection, """
            CREATE TRIGGER RejectSyntheticProgress ON WorkerServiceLog AFTER INSERT AS
            BEGIN THROW 51000, 'Synthetic progress failure', 1; END
            """);
        await using (var context = Context())
        {
            var jobLock = Lock(context);
            var progress = new ServiceLogService(new ServiceLogRepository(context), new BatchTests.Clock(DateTime.Today));
            var service = new QualityCheckService(new QualityCheckDBRepository(context, jobLock),
                new BatchTests.Person(new PersonDto()), progress, NullLogger<QualityCheckService>.Instance);
            var job = new QualityCheckJob(jobLock, progress,
                new DAXService(new BatchTests.Source([BatchTests.Row("1", DateTime.Today.AddHours(-1))], [])),
                service, new BatchTests.Clock(DateTime.Today), NullLogger<QualityCheckJob>.Instance);
            Assert.Equal(1, await Worker.RunOnceAsync(job, NullLogger.Instance, default));
        }
        await using var verification = Context();
        Assert.Empty(await verification.QualityCheckDetails.ToListAsync());
        Assert.Empty(await verification.Set<QualityCheck>().ToListAsync());
        Assert.Empty(await verification.ServiceLog.ToListAsync());
        await Lock(verification).AcquireAsync(default);
    }

    [Fact]
    public async Task DaxSqlQueries_UseSeparateContextsAndPreserveDateAndExclusionRules()
    {
        var daxOptions = new DbContextOptionsBuilder<DAXContext>().UseSqlServer(_connection).Options;
        await using (var context = new DAXContext(daxOptions))
        {
            foreach (var batch in Regex.Split(context.Database.GenerateCreateScript(), @"(?im)^\s*GO\s*$"))
                if (!string.IsNullOrWhiteSpace(batch))
                    await context.Database.ExecuteSqlRawAsync(batch);
            var lower = new DateTime(2026, 11, 1);
            var upper = lower.AddDays(3);
            context.DAXVendBankAccount.AddRange(
                BatchTests.Row("1", lower), BatchTests.Row("2", upper),
                BatchTests.Row("3", lower.AddHours(1), modifier: "excluded"),
                BatchTests.Row("04", lower.AddHours(2)), BatchTests.Row("04", lower.AddHours(3)),
                BatchTests.Row("04", lower.AddHours(4), expiry: upper.AddYears(1)),
                BatchTests.Row("4", lower.AddHours(5), expiry: upper.AddYears(1)));
            await context.SaveChangesAsync();
            var factory = new DaxFactory(daxOptions);
            var service = new DAXService(new DAXRepository(factory,
                Options.Create(new WorkerOptions { ExcludeList = ["excluded"] })));
            var result = await service.GetQualityCheckData(lower, upper, default);
            Assert.Equal(2, factory.ContextsCreated);
            Assert.Equal(3, result.Count);
            Assert.Equal(2, result.Count(x => x.VENDACCOUNT == "04"));
            Assert.Single(result, x => x.VENDACCOUNT == "4");
        }
    }

    private QualityCheckDBContext Context() => new(new DbContextOptionsBuilder<QualityCheckDBContext>()
        .UseSqlServer(_connection).Options);

    private static QualityCheckLock Lock(QualityCheckDBContext context) =>
        new(context, NullLogger<QualityCheckLock>.Instance);

    private static async Task Execute(string connection, string sql)
    {
        await using var client = new SqlConnection(connection);
        await client.OpenAsync();
        await using var command = client.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private sealed class ReadTrap : IServiceLogService
    {
        public bool Read { get; private set; }
        public Task<DateTime> GetLastChange(CancellationToken token) { Read = true; throw new InvalidOperationException(); }
        public void UpdateServiceLog(DateTime last, int count) => throw new InvalidOperationException();
    }

    private sealed class DaxFactory(DbContextOptions<DAXContext> options) : IDbContextFactory<DAXContext>
    {
        private int _count;
        public int ContextsCreated => _count;
        public DAXContext CreateDbContext() { Interlocked.Increment(ref _count); return new DAXContext(options); }
    }
}
