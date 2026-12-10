using BAQU.Collections;
using BAQU.Services;
using BAQU.Telemetry;
using BAQU.Workers;

try
{
    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
    {
        ContentRootPath = AppContext.BaseDirectory
    });
    builder.Logging.ClearProviders();
    builder.Logging.AddJsonConsole();
    // The HttpClient logs include request URLs, which contain person identifiers. EF Core keeps its warnings and errors.
    builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.None);
    builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
    
    Settings.Validate(builder.Configuration);
    // Declared before the host so it is disposed, and the spans flushed, after the host has stopped.
    using var telemetry = ApplicationTelemetry.CreateProvider(TelemetrySettings.Resolve(builder.Configuration));
    builder.Services.AddServices(builder.Configuration);

    using var host = builder.Build();
    await host.StartAsync();

    var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
    var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("BAQU.Job");
    
    int result;
    await using (var scope = host.Services.CreateAsyncScope())
        result = await Worker.RunOnceAsync(scope.ServiceProvider.GetRequiredService<IQualityCheckJob>(),
            logger, lifetime.ApplicationStopping);

    await host.StopAsync();
    
    return result;
}
catch (SettingsException exception)
{
    Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
    {
        Event = "ConfigurationInvalid",
        Error = exception.Message
    }));
    return 1;
}
catch (Exception exception)
{
    Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
    {
        Event = "StartupOrShutdownFailed",
        FailureType = exception.GetType().Name,
        Error = exception.ToString()
    }));
    return 1;
}
