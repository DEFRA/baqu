using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Azure.Core;
using BAQU.Entities;
using BAQU.Workers;
using Microsoft.Extensions.Options;

namespace BAQU.Repository;

public class PeopleRepository(HttpClient client, TokenCredential credential,
    IOptions<PeopleApiOptions> options, ILogger<PeopleRepository> logger) : IPeopleRepository
{
    public async Task<PersonDto> Get(string id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            logger.LogWarning("PeopleLookupEmptyIdentifier");
            return new PersonDto();
        }

        var token = await credential.GetTokenAsync(new TokenRequestContext([options.Value.Scope]), cancellationToken);
        var state = Guid.NewGuid().ToString("N");
        var route = Regex.IsMatch(id, @"^(dt2\/)?[a-zA-Z]{2}\d{6}$") ? "by-samaccount"
            : Regex.IsMatch(id, @"^([mM])\d{6,7}|(cx|CX)\d{5}$") ? "by-sid" : "by-mailnickname";

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{options.Value.BaseUrl.TrimEnd('/')}/getusers/{route}/{id}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        request.Headers.Add("X-State", state);
        request.Headers.Add("X-GetManager", "true");

        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        if (!response.Headers.TryGetValues("X-State", out var states) || !states.SequenceEqual([state]))
            throw new InvalidOperationException("People API response state did not match the request.");

        var user = (await response.Content.ReadFromJsonAsync<List<PersonDto>>(cancellationToken))?.FirstOrDefault();
        if (user is null)
        {
            logger.LogWarning("PeopleLookupNoMatch");
            return new PersonDto();
        }
        if (string.IsNullOrWhiteSpace(user.DisplayName))
        {
            // Legacy behaviour: a user without a display name is treated as not found, so the names fall back.
            logger.LogWarning("PeopleLookupMissingDisplayName");
            return new PersonDto();
        }
        return user;
    }
}
