namespace BAQU.Entities;

// The part of the People API response that BAQU reads. The API returns Microsoft Graph user objects; the manager's
// names arrive under "additionalData". Anything else in the response is ignored.
public sealed record PersonDto(string? Surname = null, string? GivenName = null, string? DisplayName = null,
    ManagerDto? Manager = null);

public sealed record ManagerDto(ManagerNames? AdditionalData = null);

public sealed record ManagerNames(string? DisplayName = null, string? Surname = null, string? GivenName = null);
