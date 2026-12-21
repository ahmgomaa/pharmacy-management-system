namespace Pharmacy.Application.Abstractions;

public interface ITokenHasher
{
    string Hash(string rawToken);
}
