using System.Collections.Concurrent;
using System.Diagnostics;
using Azure.Identity;
using BAQU.Services;
using BAQU.Telemetry;
using BAQU.Workers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BAQU.Tests;

public class TelemetryTests
{
    private const string Connection = "InstrumentationKey=33333333-3333-3333-3333-333333333333;IngestionEndpoint=https://unused.invalid/";
    private const string Identity = "33333333-3333-3333-3333-333333333333";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void MissingOrBlankConnection_IsDisabled(string? connection)
    {
        var settings = Resolve(TelemetrySettings.ConnectionStringKey, connection);
        Assert.False(settings.Enabled);
        Assert.Null(settings.CreateCredential());
    }

    [Fact]
    public void BlankAzureVariableDisablesEvenWhenAlternativeKeyIsConfigured()
    {
        var settings = Resolve(
            (TelemetrySettings.ConnectionStringKey, ""), (TelemetrySettings.AlternativeConnectionStringKey, Connection));
        Assert.False(settings.Enabled);
    }

    [Fact]
    public void AzureVariableWinsAndAlternativeIsUsedOnlyWhenItIsAbsent()
    {
        Assert.Equal("primary", Resolve(
            (TelemetrySettings.ConnectionStringKey, "primary"), (TelemetrySettings.AlternativeConnectionStringKey, "alternative")).ConnectionString);
        Assert.Equal("alternative", Resolve(TelemetrySettings.AlternativeConnectionStringKey, "alternative").ConnectionString);
    }

    [Fact]
    public void ValidIdentity_CreatesManagedIdentityCredential()
    {
        var settings = Resolve(
            (TelemetrySettings.ConnectionStringKey, Connection), (TelemetrySettings.ManagedIdentityClientIdKey, Identity));
        Assert.IsType<ManagedIdentityCredential>(settings.CreateCredential());
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void InvalidIdentity_Throws(string identity) => Assert.Throws<SettingsException>(() => Resolve(
        (TelemetrySettings.ConnectionStringKey, Connection), (TelemetrySettings.ManagedIdentityClientIdKey, identity)));

    [Fact]
    public void IdentityWithoutConnection_ThrowsInsteadOfDisablingTelemetry() =>
        Assert.Throws<SettingsException>(() => Resolve(
            (TelemetrySettings.ConnectionStringKey, null), (TelemetrySettings.ManagedIdentityClientIdKey, Identity)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunSpan_RecordsOutcomeWithoutExceptionMessage(bool fail)
    {
        var marker = Guid.NewGuid().ToString("N");
        var completed = new ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ApplicationTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = completed.Add
        };
        ActivitySource.AddActivityListener(listener);

        var exitCode = await Worker.RunOnceAsync(new MarkedJob(marker, fail), NullLogger.Instance, default);

        var span = Assert.Single(completed, activity => marker.Equals(activity.GetTagItem("test.marker")));
        Assert.Equal(fail ? 1 : 0, exitCode);
        Assert.Equal(fail ? ActivityStatusCode.Error : ActivityStatusCode.Ok, span.Status);
        Assert.Equal(fail ? "failed" : "succeeded", span.GetTagItem("batch.outcome"));
        Assert.Equal(fail ? typeof(InvalidOperationException).FullName : null, span.GetTagItem("error.type"));
        Assert.Null(span.GetTagItem("exception.message"));
        Assert.True(string.IsNullOrEmpty(span.StatusDescription));
    }

    private static TelemetrySettings Resolve(string key, string? value) => Resolve((key, value));

    private static TelemetrySettings Resolve(params (string Key, string? Value)[] values) =>
        TelemetrySettings.Resolve(new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(x => new KeyValuePair<string, string?>(x.Key, x.Value))).Build());

    private sealed class MarkedJob(string marker, bool fail) : IQualityCheckJob
    {
        public Task RunAsync(CancellationToken cancellationToken)
        {
            Activity.Current?.SetTag("test.marker", marker);
            return fail ? throw new InvalidOperationException("sensitive-message") : Task.CompletedTask;
        }
    }
}
