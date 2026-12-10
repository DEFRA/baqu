using BAQU.Entities;

namespace BAQU.Services;

public interface IPeopleService
{
    Task<PersonDto> GetPerson(string id, CancellationToken cancellationToken);
}
