namespace Pharmacy.Desktop.Core.Infrastructure;

public interface IApiClient : IMedicinesGateway
{
    Task<ApiResult<LoginResponseDto>> LoginAsync(string username, string password, CancellationToken cancellationToken);
    Task<bool> IsHealthyAsync(CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<BatchDto>>> GetBatchesAsync(Guid productId, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<MedicineDto>>> GetAlternativesAsync(Guid productId, CancellationToken cancellationToken);

    Task<ApiResult<ShiftDto>> GetCurrentShiftAsync(CancellationToken cancellationToken);

    Task<ApiResult<ShiftDto>> OpenShiftAsync(decimal openingAmount, CancellationToken cancellationToken);

    Task<ApiResult<SaleResultDto>> CreateSaleAsync(Guid shiftId, IReadOnlyList<SaleLineInput> lines,
        IReadOnlyList<SalePaymentInput> payments, Guid? prescriptionId, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<SaleSummaryDto>>> FindSalesAsync(string receiptNo, CancellationToken cancellationToken);

    Task<ApiResult<SaleDetailDto>> GetSaleAsync(Guid saleId, CancellationToken cancellationToken);

    Task<ApiResult<ReturnResultDto>> CreateSalesReturnAsync(Guid saleId, string? reason,
        IReadOnlyList<ReturnLineInput> lines, CancellationToken cancellationToken);

    Task<ApiResult<ShiftDetailDto>> GetCurrentShiftDetailAsync(CancellationToken cancellationToken);

    Task<ApiResult<ShiftDetailDto>> OpenShiftDetailAsync(decimal openingAmount, CancellationToken cancellationToken);

    Task<ApiResult<ShiftDetailDto>> CloseShiftAsync(Guid shiftId, decimal actualClosingAmount, CancellationToken cancellationToken);

    Task<ApiResult<CashMovementDto>> AddCashMovementAsync(string kind, decimal amount, string? reason, Guid? shiftId,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<CashMovementDto>>> GetCashMovementsAsync(CancellationToken cancellationToken);

    Task<ApiResult<GoodsReceiptResultDto>> CreateGoodsReceiptAsync(Guid? supplierId,
        IReadOnlyList<GoodsReceiptLineInput> lines, string? purchaseOrderNumber, string? supplierInvoiceNumber,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<SupplierDto>>> GetSuppliersAsync(string? query, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<CustomerDto>>> GetCustomersAsync(string? query, CancellationToken cancellationToken);

    Task<ApiResult<CustomerDto>> GetCustomerAsync(Guid id, CancellationToken cancellationToken);

    Task<ApiResult<CustomerDto>> SaveCustomerAsync(CustomerWrite customer, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ConsumptionDto>>> GetConsumptionAsync(string? query, bool sortByConsumption,
        CancellationToken cancellationToken);

    Task<ApiResult<StockCountDetailDto>> CreateStockCountAsync(IReadOnlyList<StockCountLineInput> lines, string? scope,
        CancellationToken cancellationToken);

    Task<ApiResult<StockCountDetailDto>> PostStockCountAsync(Guid stockCountId, CancellationToken cancellationToken);

    Task<ApiResult<StockCountDetailDto>> GetStockCountAsync(Guid stockCountId, CancellationToken cancellationToken);
    Task<ApiResult<IReadOnlyList<SalesSummaryRowDto>>> GetSalesSummaryAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<StockOnHandRowDto>>> GetStockOnHandAsync(CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ProfitRowDto>>> GetProfitAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ExpiryAlertDto>>> GetExpiryAlertsAsync(int days, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<IntegrationMessageDto>>> GetIntegrationMessagesAsync(string? status,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<DayReceiptDto>>> GetDayReceiptsAsync(DateOnly day, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ItemSalesRowDto>>> GetItemSalesAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ItemSaleLineDto>>> GetItemSaleLinesAsync(Guid medicineId, DateOnly from, DateOnly to,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<StockMovementRowDto>>> GetStockMovementsAsync(string? query, DateOnly from, DateOnly to,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<SalesInvoiceRowDto>>> GetSalesInvoicesAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<PurchaseInvoiceRowDto>>> GetPurchaseInvoicesAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken);
    Task<ApiResult<IReadOnlyList<PrescriptionDto>>> GetPrescriptionsAsync(string? query, string? status,
        CancellationToken cancellationToken);

    Task<ApiResult<PrescriptionDetailDto>> GetPrescriptionAsync(Guid id, CancellationToken cancellationToken);

    Task<ApiResult<PrescriptionDto>> CreatePrescriptionAsync(PrescriptionWrite write, CancellationToken cancellationToken);

    Task<ApiResult<PrescriptionDetailDto>> DispensePrescriptionAsync(Guid prescriptionId, Guid saleId,
        CancellationToken cancellationToken);

    Task<ApiResult<PrescriptionCheckDto>> ValidatePrescriptionAsync(Guid prescriptionId,
        IReadOnlyList<PrescriptionCartLineInput> lines, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ControlledRegisterEntryDto>>> GetControlledRegisterAsync(string? query,
        DateOnly? from, DateOnly? to, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<TaxDocumentDto>>> GetTaxDocumentsAsync(string? query, string? status,
        CancellationToken cancellationToken);

    Task<ApiResult<bool>> RetryTaxDocumentAsync(Guid id, CancellationToken cancellationToken);

    Task<ApiResult<TaxSettingsDto>> GetTaxSettingsAsync(CancellationToken cancellationToken);

    Task<ApiResult<TaxSettingsDto>> SaveTaxSettingsAsync(string taxpayerRegistration, string environment,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<TraceabilityEventDto>>> GetTraceabilityEventsAsync(string? query, string? status,
        CancellationToken cancellationToken);

    Task<ApiResult<bool>> RetryTraceabilityEventAsync(Guid id, CancellationToken cancellationToken);

    Task<ApiResult<bool>> QuarantineBatchAsync(Guid batchId, string reason, CancellationToken cancellationToken);
}
