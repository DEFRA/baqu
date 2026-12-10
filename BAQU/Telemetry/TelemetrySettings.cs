using Azure.Core;
using Azure.Identity;
using BAQU.Workers;

namespace BAQU.Telemetry;

// Same contract as the other DEFRA applications: telemetry is off unless a connection string is configured, and an
// optional user-assigned managed identity authenticates ingestion (required when local authentication is disabled
// on the Application Insights resource).
public sealed class TelemetrySettings
{
    public const string ConnectionStringKey = "APPLICATIONINSIGHTS_CONNECTION_STRING";
    public const string AlternativeConnectionStringKey = "ApplicationInsights:ConnectionString";
    public const string ManagedIdentityClientIdKey = "Telemetry:ManagedIdentityClientId";

    public string? ConnectionString { get; private init; }
    public string? ManagedIdentityClientId { get; private init; }

    public bool Enabled => !string.IsNullOrWhiteSpace(ConnectionString);

    public static TelemetrySettings Resolve(IConfiguration configuration)
    {
        // The Azure environment variable wins; the alternative key is used only when it is absent, not blank.
        var connectionString = configuration[ConnectionStringKey] ?? configuration[AlternativeConnectionStringKey];
        var identity = configuration[ManagedIdentityClientIdKey];

        // An explicitly empty identity is a configuration error, not an opt-out.
        if (identity != null)
        {
            if (!Guid.TryParse(identity, out var clientId) || clientId == Guid.Empty)
                throw new SettingsException(ManagedIdentityClientIdKey + " must identify the user-assigned managed identity.");
            // A deployment mistake must not silently disable telemetry.
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new SettingsException(ManagedIdentityClientIdKey + " requires an Application Insights connection string.");
        }

        return new TelemetrySettings { ConnectionString = connectionString, ManagedIdentityClientId = identity };
    }

    // Null without an identity: ingestion then uses the connection string alone. There is deliberately no
    // developer-credential fallback.
    public TokenCredential? CreateCredential() => ManagedIdentityClientId == null
        ? null
        : new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(ManagedIdentityClientId));
}
