using BAQU.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace BAQU.Repository;

public interface IQualityCheckLock
{
    Task AcquireAsync(CancellationToken cancellationToken);
    Task EnsureHeldAsync(CancellationToken cancellationToken);
}

// A session-scoped SQL application lock on the QC connection, so overlapping runs cannot both process the same
// rows. The lock lives and dies with that connection (no pooling, no reconnect, no EF retry strategy).
public sealed class QualityCheckLock(QualityCheckDBContext context, ILogger<QualityCheckLock> logger) : IQualityCheckLock
{
    private const string Resource = "BAQU.QualityCheckJob";
    private const int Attempts = 5;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);

    public async Task AcquireAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await context.Database.OpenConnectionAsync(cancellationToken);
                var result = Convert.ToInt32(await Scalar("""
                    DECLARE @result int;
                    EXEC @result = sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive',
                        @LockOwner='Session', @LockTimeout=0, @DbPrincipal='public';
                    SELECT @result;
                    """, cancellationToken));
                if (result < 0)
                    throw new InvalidOperationException("BatchLockNotAcquired");
                return;
            }
            // The QC database may be unreachable at first, for example while it resumes.
            catch (SqlException exception) when (exception.IsTransient && attempt < Attempts)
            {
                logger.LogWarning("BatchLockConnectFailed Attempt={Attempt}", attempt);
                await context.Database.CloseConnectionAsync();
                await Task.Delay(RetryDelay, cancellationToken);
            }
        }
    }

    // EF reopens a dropped connection as a new session, which would not hold the lock.
    public async Task EnsureHeldAsync(CancellationToken cancellationToken)
    {
        var mode = await Scalar("SELECT APPLOCK_MODE('public', @resource, 'Session');", cancellationToken);
        if (mode as string != "Exclusive")
            throw new InvalidOperationException("BatchLockNotHeld");
    }

    private async Task<object?> Scalar(string sql, CancellationToken cancellationToken)
    {
        using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        command.Parameters.Add(new SqlParameter("@resource", Resource));
        return await command.ExecuteScalarAsync(cancellationToken);
    }
}
