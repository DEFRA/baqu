using BAQU.Workers;
using Microsoft.Extensions.Options;

namespace BAQU.Providers;

public interface IDateTimeProvider
{
    DateTime Now { get; }
    DateTime Today => Now.Date;
}

public sealed class DateTimeProvider(IOptions<WorkerOptions> options, TimeProvider timeProvider) : IDateTimeProvider
{
    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZoneId);
    public DateTime Now => DateTime.SpecifyKind(
        TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), _zone).DateTime, DateTimeKind.Unspecified);
}
