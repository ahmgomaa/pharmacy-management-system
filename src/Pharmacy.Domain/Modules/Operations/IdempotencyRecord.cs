using Pharmacy.Domain.Common;

namespace Pharmacy.Domain.Modules.Operations;

public static class IdempotencyStatuses
{
    public const string InProgress = "IN_PROGRESS";
    public const string Completed = "COMPLETED";
    public const string Failed = "FAILED";
}

public class IdempotencyRecord : Entity
{
    public string IdempotencyKey { get; set; } = string.Empty;
    public Guid UserId { get; set; }
    public string Operation { get; set; } = string.Empty;
    public string RequestHash { get; set; } = string.Empty;
    public int? HttpStatus { get; set; }
    public string? ResponsePayloadJson { get; set; }
    public string Status { get; set; } = IdempotencyStatuses.InProgress;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
}
