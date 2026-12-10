using System.Net;
using Azure.Core;
using BAQU.Repository;
using BAQU.Services;
using BAQU.Workers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace BAQU.Tests;

public class PeopleTests
{
    [Theory]
    [InlineData("ab123456", "by-samaccount/ab123456")]
    [InlineData("dt2/ab123456", "by-samaccount/dt2/ab123456")]
    [InlineData("m123456", "by-sid/m123456")]
    [InlineData("jane.doe", "by-mailnickname/jane.doe")]
    public async Task Client_UsesPeopleResourceBearerAndRoute_WithStateAndManager(string id, string expected)
    {
        var credential = new Credential();
        var handler = new Handler(request =>
        {
            Assert.EndsWith("/getusers/" + expected, request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("synthetic-token", request.Headers.Authorization?.Parameter);
            Assert.False(request.Headers.Contains("X-API-Key"));
            Assert.Equal("true", Assert.Single(request.Headers.GetValues("X-GetManager")));
            // Shaped like the real response: a serialised Microsoft Graph user, with many null and unrelated properties.
            return Response(request, """[{"aboutMe":null,"accountEnabled":null,"displayName":"Alice Example","employeeId":"E1","givenName":"Alice","mail":"alice.example@example.test","mailNickname":"aexample","manager":{"deletedDateTime":null,"additionalData":{"displayName":"Bob Example","givenName":"Bob","surname":"Example","mail":"bob.example@example.test"},"backingStore":{"initializationCompleted":true,"returnOnlyChangedValues":false},"id":"manager-id","odataType":null},"officeLocation":"Office","surname":"Example","userPrincipalName":"alice.example@example.test","additionalData":{},"backingStore":{"initializationCompleted":true,"returnOnlyChangedValues":false},"id":null,"odataType":"#microsoft.graph.user"}]""");
        });
        using var services = Services(handler, credential);
        var user = await services.GetRequiredService<IPeopleRepository>().Get(id, default);
        Assert.Equal("Example", user.Surname);
        Assert.Equal("api://synthetic-people/.default", Assert.Single(credential.Scopes!));
        var writer = new BatchTests.Writer();
        var qc = new QualityCheckService(writer, new BatchTests.Person(user), new BatchTests.Logs(), NullLogger<QualityCheckService>.Instance);
        await qc.CreateQualityChecks([BatchTests.Row("1", DateTime.Today)], DateTime.Today.AddDays(-1), default);
        Assert.Equal("Example, Bob", Assert.Single(writer.Checks).ManagerName);
    }

    [Theory]
    [InlineData("403")]
    [InlineData("state")]
    public async Task ClientFailure_AbortsWholePreparationBeforeAnyWrites(string failure)
    {
        var calls = 0;
        var handler = new Handler(request =>
        {
            if (++calls == 1)
                return Response(request, """[{"surname":"First","givenName":"Person","displayName":"First Person"}]""");
            var response = Response(request, "[]");
            if (failure == "403")
                response.StatusCode = HttpStatusCode.Forbidden;
            if (failure == "state")
            {
                response.Headers.Remove("X-State");
                response.Headers.Add("X-State", "wrong");
            }
            return response;
        });
        using var services = Services(handler, new Credential());
        var writer = new BatchTests.Writer();
        var logs = new BatchTests.Logs();
        var service = new QualityCheckService(writer, new PeopleService(services.GetRequiredService<IPeopleRepository>()),
            logs, NullLogger<QualityCheckService>.Instance);
        await Assert.ThrowsAnyAsync<Exception>(() => service.CreateQualityChecks([
            BatchTests.Row("1", DateTime.Today.AddDays(-2)), BatchTests.Row("2", DateTime.Today.AddDays(-1))
        ], DateTime.Today.AddDays(-3), default));
        Assert.Equal(0, writer.Calls);
        Assert.Empty(logs.Updates);
    }

    [Fact]
    public async Task EmptySuccessfulListReturnsEmptyUserForAttributionFallback()
    {
        using var services = Services(new Handler(request => Response(request, "[]")), new Credential());
        var user = await services.GetRequiredService<IPeopleRepository>().Get("nobody", default);
        Assert.Null(user.Surname);
        Assert.Null(user.DisplayName);
    }

    [Fact]
    public async Task UserWithoutDisplayNameIsTreatedAsNotFound()
    {
        using var services = Services(new Handler(request =>
            Response(request, """[{"surname":"Example","givenName":"Alice","displayName":null}]""")), new Credential());
        var user = await services.GetRequiredService<IPeopleRepository>().Get("ab123456", default);
        Assert.Null(user.Surname);
        Assert.Null(user.GivenName);
    }

    private static ServiceProvider Services(Handler handler, Credential credential)
    {
        var services = new ServiceCollection();
        services.AddSingleton<TokenCredential>(credential);
        services.AddSingleton(Options.Create(new PeopleApiOptions
        {
            BaseUrl = "https://synthetic.invalid", Scope = "api://synthetic-people/.default"
        }));
        services.AddSingleton<Microsoft.Extensions.Logging.ILogger<PeopleRepository>>(NullLogger<PeopleRepository>.Instance);
        services.AddHttpClient<IPeopleRepository, PeopleRepository>()
            .ConfigurePrimaryHttpMessageHandler(() => handler).RemoveAllLoggers();
        return services.BuildServiceProvider();
    }

    private static HttpResponseMessage Response(HttpRequestMessage request, string json)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        response.Headers.Add("X-State", request.Headers.GetValues("X-State"));
        return response;
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(respond(request));
    }

    private sealed class Credential : TokenCredential
    {
        public string[]? Scopes { get; private set; }
        public override AccessToken GetToken(TokenRequestContext context, CancellationToken token)
        {
            Scopes = context.Scopes;
            return new AccessToken("synthetic-token", DateTimeOffset.UtcNow.AddMinutes(5));
        }
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken token) =>
            ValueTask.FromResult(GetToken(context, token));
    }
}
