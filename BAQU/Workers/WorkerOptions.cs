using Microsoft.Data.SqlClient;

namespace BAQU.Workers;

public sealed class WorkerOptions
{
    public string TimeZoneId { get; set; } = "";
    public List<string> ExcludeList { get; set; } = [];
}

public sealed class PeopleApiOptions
{
    public string BaseUrl { get; set; } = "";
    public string Scope { get; set; } = "";
    public string? ManagedIdentityClientId { get; set; }
}

public sealed class SettingsException(string message) : Exception(message);

public static class Settings
{
    public static void Validate(IConfiguration configuration)
    {
        var options = configuration.GetSection("Options").Get<WorkerOptions>() ?? new();
        if (string.IsNullOrWhiteSpace(options.TimeZoneId))
            throw new SettingsException("Options:TimeZoneId is required.");

        try { _ = TimeZoneInfo.FindSystemTimeZoneById(options.TimeZoneId); }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new SettingsException("Options:TimeZoneId must identify an installed business timezone.");
        }

        foreach (var name in new[] { "DAX", "QC" })
        {
            if (string.IsNullOrWhiteSpace(configuration.GetConnectionString(name)))
                throw new SettingsException("DAX and QC connection strings are required.");
            
            SqlConnectionStringBuilder sql;
            
            try { sql = new SqlConnectionStringBuilder(configuration.GetConnectionString(name)); }
            catch (ArgumentException) { throw new SettingsException("DAX or QC connection string syntax is invalid."); }
            
            if (string.IsNullOrWhiteSpace(sql.DataSource) || string.IsNullOrWhiteSpace(sql.InitialCatalog))
                throw new SettingsException("SQL server and database must be explicit.");
        }

        var api = configuration.GetSection("PeopleApi").Get<PeopleApiOptions>() ?? new();
        
        if (!Uri.TryCreate(api.BaseUrl, UriKind.Absolute, out var url) || url.Scheme != "https")
            throw new SettingsException("PeopleApi:BaseUrl must be an absolute HTTPS URL.");
        
        if (!api.Scope.EndsWith("/.default", StringComparison.Ordinal))
            throw new SettingsException("PeopleApi:Scope must be the People API application ID URI ending in /.default.");
    }

    public static string QcConnectionString(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString)
        {
            ConnectRetryCount = 0,
            Pooling = false
        };
        
        // A session lock cannot survive a reconnect or a pooled connection.
        return builder.ConnectionString;
    }
}
