using System.Threading.Tasks;
using SodaFlow.Functional;

internal sealed record User(string Name);

internal sealed class Repository
{
    public Task<Maybe<User>> FindAsync(int id) => Task.FromResult(Maybe.Some(new User("Ada")));
}

string id = "1";
Repository repository = new Repository();
