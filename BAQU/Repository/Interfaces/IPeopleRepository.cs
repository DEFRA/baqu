using BAQU.Entities;

namespace BAQU.Repository;

public interface IPeopleRepository
{
    Task<PersonDto> Get(string id, CancellationToken cancellationToken);
}
