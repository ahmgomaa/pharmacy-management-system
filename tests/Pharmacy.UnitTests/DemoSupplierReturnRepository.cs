using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// The draft supplier return the expiry screen writes, served the way the real repository serves it: the demo
/// client issues the number, so a test that reads the draft's number reads the same one the program shows. A
/// call this fake is not built for throws rather than pretending a return was written.
/// </summary>
internal sealed class DemoSupplierReturnRepository(DemoApiClient client) : ISupplierReturnWriteRepository
{
    public async Task<SupplierReturnWriteResult> CreateAsync(SupplierReturnWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        var line = request.Lines.Single();
        var result = await client.CreateDraftSupplierReturnAsync(line.BatchId, line.Quantity, request.Reason,
            cancellationToken);
        if (result is not { IsSuccess: true, Value: { } draft })
        {
            return SupplierReturnWriteResult.Fail(result.Error?.Code ?? "INVALID_REQUEST",
                result.Error?.Message ?? "The draft could not be written.", 400);
        }

        return SupplierReturnWriteResult.Ok(new SupplierReturnCreated(draft.Id, draft.ReturnNumber, "EXPIRY",
            Guid.Empty, string.Empty, Pharmacy.Domain.Rules.CairoTime.Today, draft.Status, request.Reason,
            draft.TotalCredit, []));
    }

    public Task<SupplierReturnWriteResult> UpdateAsync(Guid id, string reason, IReadOnlyList<SupplierReturnWriteLine> lines,
        Guid branchId, Guid userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<SupplierReturnWriteResult> PostAsync(Guid id, Guid branchId, Guid userId,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<SupplierReturnDeleteResult> DeleteAsync(Guid id, Guid branchId, Guid userId,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
