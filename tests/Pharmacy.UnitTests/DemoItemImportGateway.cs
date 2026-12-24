using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// The demo client behind the import screen, served the way the real gateway serves it: the screen reads a
/// gateway, so the tests give it one over the same demo file. A call this fake cannot answer throws rather than
/// answering empty - an empty preview would look like a file with nothing in it.
/// </summary>
internal sealed class DemoItemImportGateway(DemoApiClient client) : IItemImportGateway
{
    public async Task<ApiResult<ImportPreviewDto>> PreviewAsync(string filePath, string barcodePolicy,
        CancellationToken cancellationToken)
    {
        var result = await client.ImportPreviewAsync(filePath, barcodePolicy, cancellationToken);
        return result.Value is null
            ? throw new InvalidOperationException("The demo client refused the preview: " + result.Error?.Message)
            : result;
    }

    public async Task<ApiResult<ImportBatchResultDto>> ImportBatchAsync(string filePath, int from, int count,
        string barcodePolicy, CancellationToken cancellationToken)
    {
        var result = await client.ImportBatchAsync(filePath, from, count, barcodePolicy, cancellationToken);
        return result.Value is null
            ? throw new InvalidOperationException("The demo client refused the import: " + result.Error?.Message)
            : result;
    }
}
