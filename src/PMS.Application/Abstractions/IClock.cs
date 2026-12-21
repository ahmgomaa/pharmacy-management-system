namespace PMS.Application.Abstractions;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
