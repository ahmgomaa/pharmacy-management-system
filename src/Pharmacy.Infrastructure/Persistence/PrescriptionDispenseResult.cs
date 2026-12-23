namespace Pharmacy.Infrastructure.Persistence;

/// <summary>What a dispense answers: the prescription it touched, or the refusal and the code that names it.</summary>
public sealed record PrescriptionDispenseResult(bool Success, Guid PrescriptionId, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static PrescriptionDispenseResult Ok(Guid prescriptionId) => new(true, prescriptionId);

    public static PrescriptionDispenseResult Fail(string code, string message, int statusCode) =>
        new(false, Guid.Empty, code, message, statusCode);
}
