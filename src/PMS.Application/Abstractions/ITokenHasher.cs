namespace PMS.Application.Abstractions;

public interface ITokenHasher
{
    string Hash(string rawToken);
}
