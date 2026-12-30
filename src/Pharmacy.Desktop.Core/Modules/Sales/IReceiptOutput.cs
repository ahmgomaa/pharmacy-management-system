namespace Pharmacy.Desktop.Core.Modules.Sales;

/// <summary>
/// Where a receipt goes once the sale is written: the printer the pharmacist picks, or - in a capture, where
/// nobody can answer a print dialog - a file, so the proof can read the same sheet the till would print.
/// </summary>
public interface IReceiptOutput
{
    Task<bool> PrintAsync(string jobName, string text, CancellationToken cancellationToken = default);
}
