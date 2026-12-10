using Azure.Core;
using Azure.Identity;
using BAQU.Data;
using BAQU.Providers;
using BAQU.Repository;
using BAQU.Services;
using BAQU.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BAQU.Collections;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<WorkerOptions>(configuration.GetSection("Options"));
        services.Configure<PeopleApiOptions>(configuration.GetSection("PeopleApi"));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
        services.AddDbContextFactory<DAXContext>(options =>
            options.UseSqlServer(configuration.GetConnectionString("DAX"), sql => sql.EnableRetryOnFailure(3)));
        // No retry strategy on QC: a retry would reconnect as a new session that does not hold the job lock.
        services.AddDbContext<QualityCheckDBContext>(options =>
            options.UseSqlServer(Settings.QcConnectionString(configuration.GetConnectionString("QC")!),
                sql => sql.CommandTimeout(60)));
        services.AddScoped<IQualityCheckLock, QualityCheckLock>();
        services.AddScoped<IServiceLogRepository, ServiceLogRepository>();
        services.AddScoped<IServiceLogService, ServiceLogService>();
        services.AddScoped<IQualityCheckDBRepository, QualityCheckDBRepository>();
        services.AddScoped<IQualityCheckService, QualityCheckService>();
        services.AddScoped<IDAXRepository, DAXRepository>();
        services.AddScoped<IDAXService, DAXService>();
        services.AddScoped<IPeopleService, PeopleService>();
        services.AddScoped<IQualityCheckJob, QualityCheckJob>();
        services.AddSingleton<TokenCredential>(provider => new DefaultAzureCredential(
            new DefaultAzureCredentialOptions
            {
                ManagedIdentityClientId = provider.GetRequiredService<IOptions<PeopleApiOptions>>().Value.ManagedIdentityClientId
            }));
        services.AddHttpClient<IPeopleRepository, PeopleRepository>();
        return services;
    }
}
