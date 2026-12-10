using BAQU.Entities;
using BAQU.Repository;

namespace BAQU.Services;

public class PeopleService(IPeopleRepository repository) : IPeopleService
{
    public Task<PersonDto> GetPerson(string id, CancellationToken cancellationToken) =>
        repository.Get(id, cancellationToken);
}
