using System.Diagnostics;
using Azure.Monitor.OpenTelemetry.Exporter;
using OpenTelemetry;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace BAQU.Telemetry;

public static class ApplicationTelemetry
{
    public const string SourceName = "BAQU";
    public static readonly ActivitySource Source = new(SourceName);

    // Disposing the provider flushes the exported spans, so it must outlive the batch run.
    public static TracerProvider? CreateProvider(TelemetrySettings settings)
    {
        if (!settings.Enabled)
            return null;

        var credential = settings.CreateCredential();
        return Sdk.CreateTracerProviderBuilder()
            .SetResourceBuilder(ResourceBuilder.CreateEmpty().AddService("BAQU"))
            .AddSource(SourceName)
            .AddAzureMonitorTraceExporter(options =>
            {
                options.ConnectionString = settings.ConnectionString;
                if (credential != null)
                    options.Credential = credential;
            })
            .Build();
    }
}
